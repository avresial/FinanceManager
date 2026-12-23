using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FinanceManager.Application.Transactions.Investments;

public sealed class InvestmentTradeImportService(
    IInvestmentInstrumentSearchService instrumentSearch,
    IInstrumentImportService instrumentImport,
    IAssetListingRepository listings,
    IInvestmentTransactionRepository trades,
    IInvestmentTransactionService writer,
    ImportEntryLimitValidator entryLimit,
    ILogger<InvestmentTradeImportService> logger)
{
    public const int MaxDistinctInstruments = 50;
    private const string _listingIdPrefix = "listing:";

    public async Task<Result> ImportAsync(int owner, IReadOnlyList<InvestmentTradeImportRow> rows, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (rows.Count == 0)
            return new(0, 0, 0, [], []);
        if (!await entryLimit.IsWithinPlanLimit(owner, rows.Count))
            return new(0, rows.Count, 0, [ImportEntryLimitValidator.LimitExceededMessage], []);

        var instrumentCount = rows.Select(row => row.Instrument?.Trim())
            .Where(instrument => !string.IsNullOrEmpty(instrument) && !instrument.StartsWith(_listingIdPrefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxDistinctInstruments + 1)
            .Count();
        if (instrumentCount > MaxDistinctInstruments)
            return new(0, rows.Count, 0, [$"A CSV may contain up to {MaxDistinctInstruments} distinct instrument identifiers. Split the file and import each part separately."], []);

        List<string> errors = [];
        List<ResolvedTrade> resolved = [];
        var searches = new Dictionary<string, IReadOnlyList<InvestmentInstrumentOptionDto>>(StringComparer.OrdinalIgnoreCase);
        var catalogMatches = new Dictionary<string, AssetListing?>();
        var listingsById = new Dictionary<long, AssetListing?>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var validationError = row.GetValidationError();
            if (validationError is not null)
            {
                errors.Add(RowError(row, validationError));
                continue;
            }

            try
            {
                resolved.Add(await ResolveTradeAsync(row, searches, catalogMatches, listingsById, ct));
            }
            catch (InvestmentTransactionCommandException ex)
            {
                errors.Add(RowError(row, ex.Message));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Instrument lookup failed for investment import row {RowNumber}", row.RowNumber);
                errors.Add(RowError(row, "Instrument search failed. Try the CSV again or use a listing ID."));
            }
        }

        var existing = await ReadExistingAsync(owner, resolved, ct);
        List<ResolvedTrade> additions = [];
        List<Conflict> conflicts = [];
        var exactMatches = 0;
        foreach (var group in resolved.GroupBy(x => (x.Request.TradeDate, x.Request.AssetListingId)))
        {
            var imports = group.ToList();
            var existingTrades = existing[group.Key].ToList();
            var matches = group.Key.AssetListingId is null ? 0
                : ImportConflictDetector.GetExactMatches(imports, existingTrades, ImportKey, ExistingKey).Count();
            if (matches == 0)
            {
                additions.AddRange(imports);
                continue;
            }

            exactMatches += matches;
            foreach (var (surplus, existingCount) in ImportConflictDetector.GetImportsMissingFromExisting(imports, existingTrades, ImportKey, ExistingKey))
                conflicts.Add(new(surplus, existingCount));
        }

        var (imported, failed, unconfirmed) = await SaveAsync(owner, additions, errors, ct);
        return new(imported, rows.Count - resolved.Count + failed, exactMatches, errors, conflicts, SaveUnconfirmed: unconfirmed);
    }

    public async Task<Result> ResolveAsync(int owner, Result previous, IReadOnlySet<int> acceptedRows, CancellationToken ct)
    {
        var accepted = previous.Conflicts.Where(x => acceptedRows.Contains(x.Trade.Row.RowNumber)).ToList();
        var existing = (await ReadExistingAsync(owner, accepted.Select(x => x.Trade).ToList(), ct))
            .SelectMany(group => group)
            .CountBy(ExistingKey)
            .ToDictionary();

        // The user approved a number of additional occurrences over what was already present.
        // Consume any occurrences added since review began, including by another import job.
        var additions = accepted.GroupBy(x => ImportKey(x.Trade))
            .SelectMany(group => group.Skip(Math.Max(0, existing.GetValueOrDefault(group.Key) - group.First().ExistingOccurrences)))
            .Select(x => x.Trade)
            .ToList();

        List<string> errors = [.. previous.Errors];
        var (imported, failed, unconfirmed) = await SaveAsync(owner, additions, errors, ct);
        return new(previous.Imported + imported, previous.Failed + failed, previous.ExactMatches, errors, [],
            previous.Conflicts.Count - additions.Count, unconfirmed);
    }

    private async Task<ILookup<(DateOnly TradeDate, long? AssetListingId), InvestmentTransaction>> ReadExistingAsync(int owner, IReadOnlyList<ResolvedTrade> rows, CancellationToken ct)
    {
        var catalogRows = rows.Where(x => x.Request.AssetListingId.HasValue).ToList();
        if (catalogRows.Count == 0)
            return Array.Empty<InvestmentTransaction>().ToLookup(x => (x.TradeDate, (long?)x.AssetListingId));

        var existing = await trades.GetByUser(owner,
            catalogRows.Min(x => x.Request.TradeDate), catalogRows.Max(x => x.Request.TradeDate), ct);
        return existing.ToLookup(x => (x.TradeDate, (long?)x.AssetListingId));
    }

    private async Task<ResolvedTrade> ResolveTradeAsync(
        InvestmentTradeImportRow row,
        Dictionary<string, IReadOnlyList<InvestmentInstrumentOptionDto>> searches,
        Dictionary<string, AssetListing?> catalogMatches,
        Dictionary<long, AssetListing?> listingsById,
        CancellationToken ct)
    {
        var query = row.Instrument.Trim();
        var currency = row.Currency.Trim().ToUpperInvariant();
        var mic = row.ExchangeMic?.Trim();
        long? listingId = null;
        string? externalResultId = null;
        InstrumentDiscoveryResultDto? discoveredInstrument = null;

        if (query.StartsWith(_listingIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            AssetListing? found = null;
            if (long.TryParse(query.AsSpan(_listingIdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                && id > 0 && !listingsById.TryGetValue(id, out found))
                listingsById[id] = found = await listings.Get(id, ct);

            if (found is not { IsActive: true } listing)
                throw new InvestmentTransactionCommandException("listing_not_found", "Listing ID is invalid or inactive. Check the listing ID.");

            if (!AcceptsListing(listing.TradingCurrency, listing.ExchangeMic, currency, mic))
                throw new InvestmentTransactionCommandException("listing_mismatch", "The listing does not match the trade currency or exchange MIC.");

            listingId = listing.Id;
        }
        else
        {
            if (!searches.TryGetValue(query, out var options))
                searches[query] = options = await instrumentSearch.SearchAsync(query, 50, ct);

            var matches = options.Where(x => (Equal(query, x.Ticker) || Equal(query, x.Isin) || Equal(query, x.DisplayName))
                && AcceptsListing(x.TradingCurrency, x.ExchangeMic, currency, mic)).ToList();

            // Discovery can return the same ticker/venue without a currency alongside a confirmed match.
            var confirmed = matches.Where(option => Equal(option.TradingCurrency, currency)).ToList();
            var candidates = new List<(long? ListingId, InvestmentInstrumentOptionDto Option)>();
            foreach (var option in matches)
            {
                if (option.AssetListingId is long existingId)
                {
                    candidates.Add((existingId, option));
                    continue;
                }

                if (option.ExternalInstrument is not InstrumentDiscoveryResultDto instrument)
                    continue;

                // Use the writer's catalog identity rules before deciding that two results are distinct.
                if (!catalogMatches.TryGetValue(option.ResultId, out var existing))
                    catalogMatches[option.ResultId] = existing = await instrumentImport.FindExistingListingAsync(instrument, ct);

                if (existing is not null)
                {
                    if (existing.IsActive && AcceptsListing(existing.TradingCurrency, existing.ExchangeMic, currency, mic))
                        candidates.Add((existing.Id, option));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(option.TradingCurrency) && !string.IsNullOrWhiteSpace(option.ExchangeMic)
                    && confirmed.Any(match => Equal(match.Ticker, option.Ticker) && Equal(match.ExchangeMic, option.ExchangeMic)))
                    continue;

                candidates.Add((null, option));
            }

            var unique = candidates.DistinctBy(candidate => (candidate.ListingId,
                candidate.ListingId is null ? candidate.Option.ResultId : null)).ToList();
            if (unique.Count == 0)
                throw new InvestmentTransactionCommandException("instrument_not_found",
                    "No active listing matched. Check the ticker or ISIN, trade currency and exchange MIC, or provide listing:<id>.");
            if (unique.Count > 1)
                throw new InvestmentTransactionCommandException("instrument_ambiguous",
                    "Several listings matched. Supply the exchange MIC or use listing:<id>.");

            var match = unique[0];
            listingId = match.ListingId;
            if (listingId is null)
            {
                externalResultId = match.Option.ResultId;
                discoveredInstrument = match.Option.ExternalInstrument;
            }
        }

        return new(row, new(listingId, row.Type, row.Quantity, row.UnitPrice, currency, row.TradeDate, row.Fee, row.Notes, externalResultId),
            discoveredInstrument);
    }

    private async Task<(int Imported, int Failed, bool Unconfirmed)> SaveAsync(
        int owner, IReadOnlyList<ResolvedTrade> additions, List<string> errors, CancellationToken ct)
    {
        if (additions.Count == 0)
            return (0, 0, false);

        try
        {
            await entryLimit.EnsureWithinPlanLimit(owner, additions.Count);
        }
        catch (InvalidOperationException ex)
        {
            errors.Add(ex.Message);
            return (0, additions.Count, false);
        }

        var saved = 0;
        List<InvestmentTradeImportRow> unconfirmed = [];
        var discoveredListings = new Dictionary<string, long>();
        List<(InvestmentTradeImportRow Row, CreateInvestmentTradeRequest Request)> pending = [];
        foreach (var addition in additions)
        {
            ct.ThrowIfCancellationRequested();
            var request = addition.Request;
            if (request.ExternalInstrumentResultId is string externalId)
            {
                if (!discoveredListings.TryGetValue(externalId, out var listingId))
                {
                    // The first trade of a new instrument also adds that instrument, so it is saved on its own, after the trades before it.
                    await SavePendingAsync();
                    await SaveWithNewInstrumentAsync(addition, externalId);
                    continue;
                }

                request = request with { AssetListingId = listingId, ExternalInstrumentResultId = null };
            }

            pending.Add((addition.Row, request));
            if (pending.Count == ImportBatchSaver.BatchSize)
                await SavePendingAsync();
        }

        await SavePendingAsync();
        // One message for all of them: a single failed save can concern a whole batch.
        if (unconfirmed.Count != 0)
            errors.Add(UnconfirmedMessage(unconfirmed));
        return (saved, additions.Count - saved, unconfirmed.Count != 0);

        async Task SaveWithNewInstrumentAsync(ResolvedTrade addition, string externalId)
        {
            try
            {
                var trade = addition.DiscoveredInstrument is InstrumentDiscoveryResultDto instrument
                    ? await writer.AddDiscoveredOwnerAsync(addition.Request, owner, instrument, ct)
                    : await writer.AddOwnerAsync(addition.Request, owner, ct);
                discoveredListings[externalId] = trade.AssetListingId;
                saved++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested || ex is InvestmentTransactionCommandException)
            {
                AddError(addition.Row, ex);
            }
        }

        async Task SavePendingAsync()
        {
            if (pending.Count == 0)
                return;

            var batch = pending;
            pending = [];
            IReadOnlyList<Exception?> failures;
            try
            {
                failures = await writer.AddOwnerBatchAsync([.. batch.Select(x => x.Request)], owner, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failures = [.. batch.Select(_ => ex)];
            }

            foreach (var ((row, _), failure) in batch.Zip(failures))
            {
                if (failure is null)
                    saved++;
                else
                    AddError(row, failure);
            }
        }

        void AddError(InvestmentTradeImportRow row, Exception failure)
        {
            if (failure is InvestmentTransactionCommandException { Code: InvestmentTransactionCommandException.SaveUnconfirmedCode })
            {
                unconfirmed.Add(row);
                return;
            }

            if (failure is InvestmentTransactionCommandException)
            {
                errors.Add(RowError(row, failure.Message));
                return;
            }

            logger.LogWarning(failure, "Investment CSV row {RowNumber} could not be saved", row.RowNumber);
            errors.Add(RowError(row, "The trade could not be saved. Try importing it again."));
        }
    }

    private static bool AcceptsListing(string? listingCurrency, string? listingMic, string currency, string? mic) =>
        (string.IsNullOrWhiteSpace(listingCurrency) || Equal(listingCurrency, currency))
        && (string.IsNullOrWhiteSpace(mic) || Equal(mic, listingMic));

    private static bool Equal(string? left, string? right) => string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string RowError(InvestmentTradeImportRow row, string message) =>
        $"CSV row {row.RowNumber} ({row.Instrument}): {message}";

    private static string UnconfirmedMessage(IReadOnlyList<InvestmentTradeImportRow> rows)
    {
        const string message = "may have been saved, but this could not be confirmed. Import the file again to check: trades already saved are not added twice.";
        return rows is [var row]
            ? RowError(row, $"The trade {message}")
            : $"{rows.Count} trades between CSV rows {rows.Min(x => x.RowNumber)} and {rows.Max(x => x.RowNumber)} {message}";
    }

    private static TradeKey ImportKey(ResolvedTrade trade) => new(trade.Request.AssetListingId!.Value, trade.Request.TradeDate,
        trade.Request.Type, trade.Request.Quantity, trade.Request.UnitPrice, trade.Request.Currency, trade.Request.Fee.GetValueOrDefault());

    private static TradeKey ExistingKey(InvestmentTransaction trade) => new(trade.AssetListingId, trade.TradeDate,
        (InvestmentTransactionTypeDto)trade.Type, trade.Quantity, trade.UnitPrice, trade.Currency.Trim().ToUpperInvariant(), trade.Fee.GetValueOrDefault());

    private readonly record struct TradeKey(long ListingId, DateOnly Date, InvestmentTransactionTypeDto Type,
        decimal Quantity, decimal UnitPrice, string Currency, decimal Fee);

    public sealed record ResolvedTrade(InvestmentTradeImportRow Row, CreateInvestmentTradeRequest Request,
        InstrumentDiscoveryResultDto? DiscoveredInstrument);

    public sealed record Conflict(ResolvedTrade Trade, int ExistingOccurrences);

    /// <param name="SaveUnconfirmed">Some of the failed trades of this run may be stored.</param>
    public sealed record Result(int Imported, int Failed, int ExactMatches, IReadOnlyList<string> Errors, IReadOnlyList<Conflict> Conflicts,
        int SkippedConflicts = 0, bool SaveUnconfirmed = false);
}