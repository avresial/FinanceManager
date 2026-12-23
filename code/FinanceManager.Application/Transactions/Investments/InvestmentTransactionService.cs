using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace FinanceManager.Application.Transactions.Investments;

public sealed class InvestmentTransactionService(
    IAssetListingRepository listingRepository,
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentInstrumentSearchService instrumentSearchService,
    IInstrumentImportService instrumentImportService,
    IAtomicOperation atomicOperation,
    ICacheInvalidator cacheInvalidator,
    ICurrencyRepository currencyRepository,
    ILogger<InvestmentTransactionService> logger) : IInvestmentTransactionService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _externalAddGates = new(StringComparer.OrdinalIgnoreCase);

    public Task<InvestmentTransactionDto> AddOwnerAsync(
        CreateInvestmentTradeRequest request,
        long userId,
        CancellationToken cancellationToken = default) =>
        AddOwnerCoreAsync(request, userId, null, cancellationToken);

    public Task<InvestmentTransactionDto> AddDiscoveredOwnerAsync(
        CreateInvestmentTradeRequest request,
        long userId,
        InstrumentDiscoveryResultDto instrument,
        CancellationToken cancellationToken = default) =>
        AddOwnerCoreAsync(request, userId, instrument, cancellationToken);

    public async Task<IReadOnlyList<Exception?>> AddOwnerBatchAsync(
        IReadOnlyList<CreateInvestmentTradeRequest> requests,
        long userId,
        CancellationToken cancellationToken = default)
    {
        var listingIds = requests.Select(x => x.AssetListingId.GetValueOrDefault()).Where(id => id > 0).Distinct().ToList();
        var listings = (await listingRepository.GetByIds(listingIds, cancellationToken)).ToDictionary(x => x.Id);
        // The currency check reads the database only for a currency the listing does not confirm; its answer is the same for every trade.
        var currencyErrors = new Dictionary<(string? ListingCurrency, string Currency), Exception?>();
        var errors = new Exception?[requests.Count];
        List<(int Index, CreateInvestmentTradeRequest Request)> valid = [];
        for (var index = 0; index < requests.Count; index++)
        {
            try
            {
                ValidateRequest(requests[index]);
                if (requests[index].AssetListingId is not long listingId)
                    throw new ArgumentException("An external instrument must be added on its own.", nameof(requests));
                if (!listings.TryGetValue(listingId, out var listing))
                    throw ListingNotFound();

                var request = requests[index] with { Currency = requests[index].Currency.Trim().ToUpperInvariant() };
                if (!currencyErrors.TryGetValue((listing.TradingCurrency, request.Currency), out var currencyError))
                    currencyErrors[(listing.TradingCurrency, request.Currency)] = currencyError = await CheckCurrency(listing.TradingCurrency, request.Currency);
                errors[index] = currencyError;
                if (currencyError is null)
                    valid.Add((index, request));
            }
            catch (InvestmentTransactionCommandException ex)
            {
                errors[index] = ex;
            }
        }

        var saveStarted = false;
        try
        {
            foreach (var batch in valid.Chunk(ImportBatchSaver.BatchSize))
                await ImportBatchSaver.SaveAsync(batch, Save, OnFinished, cancellationToken);
        }
        finally
        {
            // Also when a save failed or was cancelled: its trades, or those of an earlier save, may be stored.
            if (saveStarted)
                await InvalidateCacheAsync(userId);
        }

        return errors;

        // A lookup that fails concerns only the trades that need it.
        async Task<Exception?> CheckCurrency(string? listingCurrency, string currency)
        {
            try
            {
                return await FindCurrencyErrorAsync(listingCurrency, currency, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Currency {Currency} could not be checked for imported trades", currency);
                return ex;
            }
        }

        // A refused save is tried again in parts, and each attempt needs entities no earlier attempt has tracked.
        Task Save(IReadOnlyList<(int Index, CreateInvestmentTradeRequest Request)> batch)
        {
            saveStarted = true;
            return transactionRepository.Add([.. batch.Select(x => x.Request.ToEntity(userId, x.Request.AssetListingId!.Value))], cancellationToken);
        }

        Task OnFinished(IReadOnlyList<(int Index, CreateInvestmentTradeRequest Request)> batch, Exception? failure)
        {
            if (failure is null)
                return Task.CompletedTask;

            logger.LogWarning(failure, "{TradeCount} investment transactions could not be saved for user {UserId}", batch.Count, userId);
            var error = failure is TransactionBatchRejectedException ? CreationFailed(failure) : SaveUnconfirmed(failure);
            foreach (var (index, _) in batch)
                errors[index] = error;
            return Task.CompletedTask;
        }
    }

    private async Task<InvestmentTransactionDto> AddOwnerCoreAsync(
        CreateInvestmentTradeRequest request,
        long userId,
        InstrumentDiscoveryResultDto? discoveredInstrument,
        CancellationToken cancellationToken)
    {
        ValidateRequest(request);
        var normalizedCurrency = request.Currency.Trim().ToUpperInvariant();
        request = request with { Currency = normalizedCurrency };

        var external = !string.IsNullOrWhiteSpace(request.ExternalInstrumentResultId);
        InstrumentDiscoveryResultDto? instrument = null;
        ValidatedInstrumentImport? validated = null;
        if (external)
        {
            instrument = discoveredInstrument ?? await instrumentSearchService.ResolveExternalResultAsync(
                request.ExternalInstrumentResultId!, cancellationToken);
            if (instrument is null)
                throw new InvestmentTransactionCommandException(
                    "instrument_result_expired",
                    "The external search result expired. Search for the instrument again.");

            await ValidateTransactionCurrencyAsync(instrument.TradingCurrency, normalizedCurrency, cancellationToken);

            try
            {
                // Provider validation is deliberately completed before the database transaction starts.
                validated = await instrumentImportService.ValidateForTransactionAsync(instrument, cancellationToken);
            }
            catch (InstrumentImportException ex)
            {
                throw new InvestmentTransactionCommandException(ex.Code, ex.Message, ex);
            }
        }
        else
        {
            var existingListing = await listingRepository.Get(request.AssetListingId!.Value, cancellationToken);
            if (existingListing is null)
            {
                throw ListingNotFound();
            }

            await ValidateTransactionCurrencyAsync(existingListing.TradingCurrency, normalizedCurrency, cancellationToken);
        }

        var externalGate = external
            ? _externalAddGates.GetOrAdd(GetExternalGateKey(instrument!), static _ => new(1, 1))
            : null;
        var gateTaken = false;
        var committing = false;
        try
        {
            if (externalGate is not null)
            {
                // ponytail: process-local keyed gates plus database upserts; use a distributed lock if throughput or deployment scale requires it.
                await externalGate.WaitAsync(cancellationToken);
                gateTaken = true;
            }

            var result = await atomicOperation.ExecuteAsync(async transactionCancellationToken =>
            {
                long listingId;
                bool? importedHasAutomaticPrices = null;
                if (instrument is not null)
                {
                    ImportedInstrumentDto imported;
                    try
                    {
                        imported = await instrumentImportService.ImportValidatedAsync(validated!, transactionCancellationToken);
                    }
                    catch (InstrumentImportException ex)
                    {
                        throw new InvestmentTransactionCommandException(ex.Code, ex.Message, ex);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new InvestmentTransactionCommandException(
                            "instrument_import_failed",
                            "The instrument could not be imported. No asset or transaction was created.",
                            ex);
                    }

                    listingId = imported.AssetListingId;
                    importedHasAutomaticPrices = imported.MarketDataSymbolId is not null
                        && imported.ProviderResults.Any(r => r.Status == "resolved");
                }
                else
                {
                    listingId = request.AssetListingId!.Value;
                }

                InvestmentTransactionDto result;
                try
                {
                    var transaction = await transactionRepository.Add(
                        request.ToEntity(userId, listingId),
                        transactionCancellationToken);
                    var saved = await transactionRepository.Get(transaction.EntryId, transactionCancellationToken);
                    if (saved is null)
                        throw new InvalidOperationException("The created transaction could not be reloaded.");

                    var automaticPricesAvailable = saved.AssetListing is not null
                        ? saved.AssetListing.HasEnabledSymbol
                        : importedHasAutomaticPrices ?? true;

                    result = saved.ToDto() with { AutomaticPricesAvailable = automaticPricesAvailable };
                }
                catch (InvestmentTransactionCommandException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw CreationFailed(ex);
                }

                committing = true;
                return result;
            }, cancellationToken);

            await InvalidateCacheAsync(userId);
            return result;
        }
        catch (Exception ex) when (committing)
        {
            // The database may have stored everything before the failure reached this process.
            await InvalidateCacheAsync(userId);
            if (cancellationToken.IsCancellationRequested)
                throw;

            logger.LogError(ex, "The commit of an investment transaction for user {UserId} could not be confirmed", userId);
            throw SaveUnconfirmed(ex);
        }
        catch (InvestmentTransactionCommandException)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Adding investment transaction cancelled for user {UserId}.", userId);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to add investment transaction for user {UserId}", userId);
            throw new InvestmentTransactionCommandException(
                external ? "instrument_import_failed" : "transaction_creation_failed",
                external
                    ? "The instrument could not be imported. No asset or transaction was created."
                    : "The transaction could not be saved.",
                ex);
        }
        finally
        {
            if (gateTaken)
                externalGate!.Release();
        }
    }

    // Runs after a save: a cancelled request must not skip it, and a cache failure must not turn a saved transaction into an error.
    private async Task InvalidateCacheAsync(long userId)
    {
        try
        {
            await cacheInvalidator.InvalidateUser((int)userId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Investment transactions may have been saved, but cache invalidation for user {UserId} failed", userId);
        }
    }

    private static InvestmentTransactionCommandException ListingNotFound() =>
        new("instrument_not_found", "The selected instrument no longer exists. Search for it again.");

    private static InvestmentTransactionCommandException CreationFailed(Exception exception) =>
        new("transaction_creation_failed", "The transaction could not be saved. No imported instrument data was kept.", exception);

    private static InvestmentTransactionCommandException SaveUnconfirmed(Exception exception) =>
        new(InvestmentTransactionCommandException.SaveUnconfirmedCode,
            "The transaction may have been saved, but this could not be confirmed. Check your transactions before adding it again.", exception);

    private async Task ValidateTransactionCurrencyAsync(
        string? listingTradingCurrency,
        string normalizedRequestCurrency,
        CancellationToken cancellationToken)
    {
        if (await FindCurrencyErrorAsync(listingTradingCurrency, normalizedRequestCurrency, cancellationToken) is InvestmentTransactionCommandException error)
            throw error;
    }

    private async Task<InvestmentTransactionCommandException?> FindCurrencyErrorAsync(
        string? listingTradingCurrency,
        string normalizedRequestCurrency,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(listingTradingCurrency))
        {
            if (!string.Equals(listingTradingCurrency.Trim(), normalizedRequestCurrency, StringComparison.OrdinalIgnoreCase))
            {
                return new InvestmentTransactionCommandException(
                    "currency_mismatch",
                    $"Transaction currency must match the listing's trading currency ({listingTradingCurrency.Trim().ToUpperInvariant()}).");
            }

            return null;
        }

        if (!await IsKnownCurrencyAsync(normalizedRequestCurrency, cancellationToken))
        {
            return new InvestmentTransactionCommandException(
                "invalid_currency",
                "Select a predefined currency for the transaction.");
        }

        return null;
    }

    private async Task<bool> IsKnownCurrencyAsync(string code, CancellationToken cancellationToken)
    {
        if (string.Equals(code, DefaultCurrency.PLN.ShortName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, DefaultCurrency.USD.ShortName, StringComparison.OrdinalIgnoreCase)
            || DefaultCurrency.CommonCurrencies.Any(c => string.Equals(c.ShortName, code, StringComparison.OrdinalIgnoreCase))
            || DefaultCurrency.MinorQuoteUnits.ContainsKey(code))
        {
            return true;
        }

        return await currencyRepository.GetByCode(code, cancellationToken) is not null;
    }

    private static string GetExternalGateKey(InstrumentDiscoveryResultDto instrument) =>
        $"{instrument.Ticker.Trim().ToUpperInvariant()}:{instrument.ExchangeMic ?? instrument.ExchangeCode}:{instrument.TradingCurrency}:{instrument.ListingFigi}:{instrument.Isin}";

    private static void ValidateRequest(CreateInvestmentTradeRequest request)
    {
        var hasListing = request.AssetListingId is > 0;
        var hasExternal = !string.IsNullOrWhiteSpace(request.ExternalInstrumentResultId);
        if (hasListing == hasExternal || request.AssetListingId is 0)
            throw new InvestmentTransactionCommandException(
                "instrument_source_invalid",
                "Select exactly one existing or external instrument.");

        if (request.Quantity <= 0m || request.UnitPrice < 0m
            || string.IsNullOrWhiteSpace(request.Currency)
            || request.TradeDate == default)
            throw new InvestmentTransactionCommandException(
                "transaction_creation_failed",
                "Invalid transaction details.");
    }
}