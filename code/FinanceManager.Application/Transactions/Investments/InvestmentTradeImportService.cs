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
    private const int _listingReadBatchSize = 1000;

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
        var listingsById = await ReadListingsAsync(rows, ct);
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
            if (group.Key.AssetListingId is null || !existing.Contains(group.Key))
            {
                additions.AddRange(imports);
                continue;
            }

            var stored = existing[group.Key].Select(ExistingKey).ToList();
            var exactCounts = stored.CountBy(key => key).ToDictionary();
            var counts = new Dictionary<TradeKey, int>(exactCounts);
            var remaining = stored.CountBy(key => key.WithoutPrice).ToDictionary();
            var unmatched = new List<ResolvedTrade>();
            foreach (var trade in imports)
            {
                var key = ImportKey(trade);
                if (counts.GetValueOrDefault(key) == 0)
                {
                    unmatched.Add(trade);
                    continue;
                }

                counts[key]--;
                remaining[key.WithoutPrice]--;
                exactMatches++;
            }

            // Recovery and manual edits leave no price provenance. Offer each remaining
            // candidate once for review, after all priced rows have had first claim.
            var hasExactMatch = unmatched.Count < imports.Count;
            foreach (var trade in unmatched)
            {
                var key = ImportKey(trade);
                if (key.UnitPrice == 0 && remaining.GetValueOrDefault(key) > 0)
                {
                    remaining[key]--;
                    conflicts.Add(new(trade, 1));
                }
                else if (hasExactMatch)
                {
                    conflicts.Add(new(trade, exactCounts.GetValueOrDefault(key)));
                }
                else
                {
                    additions.Add(trade);
                }
            }
        }

        var (imported, failed, unconfirmed) = await SaveAsync(owner, additions, errors, ct);
        // This file's own additions, saved with or without confirmation, must not stand for an approved row later.
        if (conflicts.Count != 0 && additions.Count != 0)
            existing = await ReadAfterSavingAsync(owner, conflicts, existing, errors, ct);
        var reviewed = conflicts.Count == 0 ? null : existing.SelectMany(group => group).Select(trade => trade.EntryId).ToHashSet();
        return new(imported, rows.Count - resolved.Count + failed, exactMatches, errors, conflicts,
            SaveUnconfirmed: unconfirmed, ReviewedTradeIds: reviewed);
    }

    private async Task<ILookup<(DateOnly TradeDate, long? AssetListingId), InvestmentTransaction>> ReadAfterSavingAsync(
        int owner, IReadOnlyList<Conflict> conflicts,
        ILookup<(DateOnly TradeDate, long? AssetListingId), InvestmentTransaction> existing, List<string> errors, CancellationToken ct)
    {
        try
        {
            return await ReadExistingAsync(owner, conflicts.Select(x => x.Trade).ToList(), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The additions are already saved, so the import must still report them.
            logger.LogWarning(ex, "Could not read the saved trades again for the review of an investment import");
            errors.Add("Your saved trades could not be read again, so a row you approve may be skipped. Check your trades after the review.");
            return existing;
        }
    }

    public async Task<Result> ResolveAsync(int owner, Result previous, IReadOnlySet<int> acceptedRows, CancellationToken ct)
    {
        var accepted = previous.Conflicts.Where(x => acceptedRows.Contains(x.Trade.Row.RowNumber)).ToList();
        // Only a trade added since the review started can stand for an approved row. A changed price or a deleted trade cannot.
        var addedTrades = (await ReadExistingAsync(owner, accepted.Select(x => x.Trade).ToList(), ct))
            .SelectMany(group => group)
            .Where(trade => previous.ReviewedTradeIds?.Contains(trade.EntryId) != true)
            .Select(ExistingKey)
            .ToLookup(key => key.WithoutPrice);

        // Reserve exact matches first so a single new trade never satisfies two approved rows.
        List<ResolvedTrade> additions = [];
        foreach (var group in accepted.GroupBy(x => ImportKey(x.Trade).WithoutPrice))
        {
            var exactCounts = addedTrades[group.Key].CountBy(key => key).ToDictionary();
            var added = addedTrades[group.Key].Count();
            foreach (var priced in group.Where(x => x.Trade.Request.UnitPrice != 0).GroupBy(x => ImportKey(x.Trade)))
            {
                var matched = Math.Min(exactCounts.GetValueOrDefault(priced.Key), priced.Count());
                added -= matched;
                additions.AddRange(priced.Skip(matched).Select(x => x.Trade));
            }

            additions.AddRange(group.Where(x => x.Trade.Request.UnitPrice == 0).Skip(added).Select(x => x.Trade));
        }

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

    /// <summary>The listings that the valid rows name by id; null marks an id that does not exist.</summary>
    private async Task<Dictionary<long, AssetListing?>> ReadListingsAsync(IReadOnlyList<InvestmentTradeImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<long, AssetListing?>();
        var ids = rows.Where(row => row.GetValidationError() is null).Select(row => ParseListingId(row.Instrument.Trim())).OfType<long>().Distinct();
        try
        {
            foreach (var batch in ids.Chunk(_listingReadBatchSize))
            {
                var found = (await listings.GetByIds(batch, ct)).ToDictionary(listing => listing.Id);
                foreach (var id in batch)
                    result[id] = found.GetValueOrDefault(id);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Each row reads its own listing then, so a failure is reported on the rows it concerns.
            logger.LogWarning(ex, "Could not read the listings of an investment import together");
        }

        return result;
    }

    private static long? ParseListingId(string query) =>
        query.StartsWith(_listingIdPrefix, StringComparison.OrdinalIgnoreCase)
        && long.TryParse(query.AsSpan(_listingIdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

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
            if (ParseListingId(query) is long id && !listingsById.TryGetValue(id, out found))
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
        decimal Quantity, decimal UnitPrice, string Currency, decimal Fee)
    {
        public TradeKey WithoutPrice => this with { UnitPrice = 0m };
    }

    public sealed record ResolvedTrade(InvestmentTradeImportRow Row, CreateInvestmentTradeRequest Request,
        InstrumentDiscoveryResultDto? DiscoveredInstrument);

    public sealed record Conflict(ResolvedTrade Trade, int ExistingOccurrences);

    /// <param name="SaveUnconfirmed">Some of the failed trades of this run may be stored.</param>
    /// <param name="ReviewedTradeIds">The saved trades the conflicts were compared with.</param>
    public sealed record Result(int Imported, int Failed, int ExactMatches, IReadOnlyList<string> Errors, IReadOnlyList<Conflict> Conflicts,
        int SkippedConflicts = 0, bool SaveUnconfirmed = false, IReadOnlySet<long>? ReviewedTradeIds = null);
}