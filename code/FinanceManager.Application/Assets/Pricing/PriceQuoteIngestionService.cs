using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Pulls quotes for an <see cref="AssetListing"/> from its enabled <see cref="MarketDataSymbol"/>s through
/// the <see cref="IStockPriceSource"/> fallback chain, normalises them with the listing's
/// <see cref="AssetListing.PriceMultiplier"/> (e.g. GBX → GBP) and stores them as <see cref="PriceQuote"/> rows.
/// </summary>
public class PriceQuoteIngestionService(
    IMarketDataSymbolRepository symbolRepository,
    IPriceQuoteRepository priceQuoteRepository,
    IStockPriceSource priceSource,
    ICurrencyRepository currencyRepository,
    IExternalServiceConfigService configService,
    ILogger<PriceQuoteIngestionService> logger) : IPriceQuoteIngestionService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _fetchLocks = new();

    public async Task FetchAndStoreAsync(AssetListing listing, DateTime start, DateTime end, CancellationToken ct = default)
    {
        // Trim the window to trading days before touching the provider chain: a window that is all
        // weekend has nothing to return, and a weekend edge only widens the request for free.
        if (!MarketCalendar.HasMarketDay(start, end))
        {
            logger.LogDebug(
                "Skipping price fetch for listing {ListingId}: {Start:yyyy-MM-dd}..{End:yyyy-MM-dd} contains no trading day.",
                listing.Id, start.Date, end.Date);
            return;
        }

        start = MarketCalendar.NextMarketDay(start);
        end = PriceQuoteCoverage.LastRequestableDay(end);

        // One lock per listing serialises every provider symbol for the same instrument.
        var fetchKey = $"INVEST_FETCH_{listing.Id}";
        var fetchLock = _fetchLocks.GetOrAdd(fetchKey, _ => new SemaphoreSlim(1, 1));
        await fetchLock.WaitAsync(ct);
        try
        {
            // Re-check after acquiring the lock so a concurrent fetch isn't repeated. The listing was loaded
            // before the lock, so its symbols may not show what that fetch asked for.
            var symbols = await symbolRepository.GetByListing(listing.Id, ct);
            var existing = await priceQuoteRepository.GetRange(
                listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);

            foreach (var symbol in await GetSourcesToAskAsync(listing, symbols, existing, start, end, ct))
            {
                await FetchFromSymbolAsync(listing, symbol, start, ct);

                // With a price to show, the page does not wait for more sources; a later call asks the next one.
                if (await HasPriceToShowAsync(listing, end, ct))
                    return;
            }
        }
        finally
        {
            fetchLock.Release();
        }
    }

    public async Task<bool> NeedsFetchAsync(
        AssetListing listing, IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end, CancellationToken ct = default) =>
        PriceQuoteCoverage.MissingDays(existing, start, end).Count > 0
        && (await GetSourcesToAskAsync(listing, listing.MarketDataSymbols, existing, start, end, ct)).Count > 0;

    private async Task<IReadOnlyList<MarketDataSymbol>> GetSourcesToAskAsync(
        AssetListing listing, IEnumerable<MarketDataSymbol> symbols, IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end, CancellationToken ct)
    {
        var ordered = symbols
            .Where(s => s.IsEnabled)
            .OrderBy(s => priceSource.SupportsProviderSelection ? priceSource.GetPriority(s.Provider) : 0)
            .ThenByDescending(s => s.IsPrimary)
            .ThenBy(s => s.Id)
            .Take(priceSource.SupportsProviderSelection ? int.MaxValue : 1);

        // A switched-off provider is not a failed one: recording a failure would mark the symbol as broken
        // and keep it in cooldown after the service is switched on again.
        List<MarketDataSymbol> usable = [];
        foreach (var symbol in ordered)
        {
            if (string.IsNullOrWhiteSpace(RawCurrencyName(listing, symbol)))
            {
                logger.LogWarning(
                    "Skipping price source for listing {ListingId} provider {Provider}: neither symbol nor listing currency is configured.",
                    listing.Id,
                    symbol.Provider);
                continue;
            }

            if ((await configService.GetServiceAsync(symbol.Provider.ToString(), ct)).IsEnabled)
                usable.Add(symbol);
        }

        var hasPriceToShow = existing.Count > 0 || await HasPriceToShowAsync(listing, end, ct);
        return PriceQuoteCoverage.SourcesToAsk(existing, usable, start, end, hasPriceToShow);
    }

    private async Task<bool> HasPriceToShowAsync(AssetListing listing, DateTime end, CancellationToken ct) =>
        await priceQuoteRepository.GetLatestOnOrBefore(listing.Id, PriceQuoteCoverage.DayEnd(end), cancellationToken: ct) is not null;

    private static string? RawCurrencyName(AssetListing listing, MarketDataSymbol symbol) =>
        string.IsNullOrWhiteSpace(symbol.Currency) ? listing.TradingCurrency : symbol.Currency;

    // Manual prices do not count, because they are left out of the comparison between sources.
    private async Task<DateTime?> GetLastDayOfAnotherSourceAsync(MarketDataSymbol symbol, DateTime before, CancellationToken ct)
    {
        DateTime? last = null;
        foreach (var provider in Enum.GetValues<MarketDataProvider>())
        {
            if (provider == symbol.Provider || provider == MarketDataProvider.Manual) continue;

            var quote = await priceQuoteRepository.GetLatestOnOrBefore(
                symbol.AssetListingId, PriceQuoteCoverage.DayEnd(before.AddDays(-1)), provider, ct);
            if (quote is not null && (last is null || quote.PriceTime.UtcDateTime.Date > last))
                last = quote.PriceTime.UtcDateTime.Date;
        }

        return last;
    }

    private async Task FetchFromSymbolAsync(
        AssetListing listing,
        MarketDataSymbol symbol,
        DateTime start,
        CancellationToken ct)
    {
        // Sources without a currency were left out before.
        var rawCurrencyName = RawCurrencyName(listing, symbol)!;

        // Every request runs through today, so it can be remembered as "every day since", and a working source always
        // has something to return: an empty answer means a failure and not merely "no price on that holiday".
        var end = PriceQuoteCoverage.LastRequestableDay(DateTime.UtcNow);

        // It also repeats the days asked for earlier, so that charts with different starts do not take turns asking.
        if (PriceQuoteCoverage.AskedFrom(symbol) is DateTime askedFrom && askedFrom < start)
            start = askedFrom;

        // And it reaches back to the last price of another source, so that there is a shared day to compare.
        if (await GetLastDayOfAnotherSourceAsync(symbol, start, ct) is DateTime otherSourceDay)
            start = otherSourceDay;

        var rawCurrency = await currencyRepository.GetOrAdd(rawCurrencyName, rawCurrencyName, ct);

        IReadOnlyList<StockPrice> prices = [];
        string? error = null;
        try
        {
            prices = priceSource.SupportsProviderSelection
                ? await priceSource.GetDailySeries(symbol.Provider, symbol.Symbol, string.Empty, start, end, rawCurrency, ct)
                : await priceSource.GetDailySeries(symbol.Symbol, string.Empty, start, end, rawCurrency, ct);
            if (prices.Count == 0) error = "No price data returned";
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Price fetch cancelled for listing {ListingId} provider {Provider} symbol {Symbol}.",
                listing.Id, symbol.Provider, symbol.Symbol);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Price fetch cancelled or timed out for listing {ListingId} provider {Provider} symbol {Symbol}.",
                listing.Id, symbol.Provider, symbol.Symbol);
            error = ex.Message;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Price fetch failed for listing {ListingId} provider {Provider} symbol {Symbol}",
                listing.Id, symbol.Provider, symbol.Symbol);
            error = ex.Message;
        }

        // An administrator can correct or switch off the symbol while the request runs. The answer is then for another instrument.
        if (!await IsUnchangedAsync(symbol, ct))
            return;

        if (error is not null)
        {
            await symbolRepository.RecordFetchResult(symbol.Id, null, error, null, ct);
            return;
        }

        var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, rawCurrencyName, prices);
        if (quotes.Count == 0)
            return;

        var stored = await priceQuoteRepository.GetRange(
            listing.Id,
            PriceQuoteCoverage.DayStart(start),
            PriceQuoteCoverage.DayEnd(end),
            ct);
        var storable = PriceQuoteMerge.SelectStorable(stored, quotes, symbol.Provider);
        if (storable.Count > 0)
            await priceQuoteRepository.UpsertRange(storable, ct);

        // Prices that do not fit also count as an answer: asking again would only return them again.
        await symbolRepository.RecordFetchResult(symbol.Id, DateTimeOffset.UtcNow, null, DateOnly.FromDateTime(start), ct);
    }

    private async Task<bool> IsUnchangedAsync(MarketDataSymbol asked, CancellationToken ct) =>
        (await symbolRepository.GetByListing(asked.AssetListingId, ct)).Any(s => s.Id == asked.Id
            && s.IsEnabled
            && s.Provider == asked.Provider
            && s.Symbol == asked.Symbol
            && s.Currency == asked.Currency);
}