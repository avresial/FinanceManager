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

            foreach (var symbol in await GetSourcesToAskAsync(symbols, existing, start, end, ct))
            {
                if (!await TryFetchFromSymbolAsync(listing, symbol, start, ct))
                    continue;

                // The next source may have the days this one left out.
                existing = await priceQuoteRepository.GetRange(
                    listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);
                if (PriceQuoteCoverage.MissingDays(existing, start, end).Count == 0)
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
        && (await GetSourcesToAskAsync(listing.MarketDataSymbols, existing, start, end, ct)).Count > 0;

    private async Task<IReadOnlyList<MarketDataSymbol>> GetSourcesToAskAsync(
        IEnumerable<MarketDataSymbol> symbols, IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end, CancellationToken ct)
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
            if ((await configService.GetServiceAsync(symbol.Provider.ToString(), ct)).IsEnabled)
                usable.Add(symbol);
        }

        return PriceQuoteCoverage.SourcesToAsk(existing, usable, start, end);
    }

    /// <summary>Returns true when quotes were stored from <paramref name="symbol"/>; false moves on to the next source.</summary>
    private async Task<bool> TryFetchFromSymbolAsync(
        AssetListing listing,
        MarketDataSymbol symbol,
        DateTime start,
        CancellationToken ct)
    {
        var rawCurrencyName = string.IsNullOrWhiteSpace(symbol.Currency) ? listing.TradingCurrency : symbol.Currency;
        if (string.IsNullOrWhiteSpace(rawCurrencyName))
        {
            logger.LogWarning(
                "Skipping price fetch for listing {ListingId} provider {Provider}: neither symbol nor listing currency is configured.",
                listing.Id,
                symbol.Provider);
            return false;
        }

        // Every request runs through today, so it can be remembered as "every day since", and a working source always
        // has something to return: an empty answer means a failure and not merely "no price on that holiday".
        var end = PriceQuoteCoverage.LastRequestableDay(DateTime.UtcNow);

        // It also repeats the days asked for earlier, so that charts with different starts do not take turns asking.
        if (PriceQuoteCoverage.AskedFrom(symbol) is DateTime askedFrom && askedFrom < start)
            start = askedFrom;

        var rawCurrency = await currencyRepository.GetOrAdd(rawCurrencyName, rawCurrencyName, ct);

        IReadOnlyList<StockPrice> prices;
        try
        {
            prices = priceSource.SupportsProviderSelection
                ? await priceSource.GetDailySeries(symbol.Provider, symbol.Symbol, string.Empty, start, end, rawCurrency, ct)
                : await priceSource.GetDailySeries(symbol.Symbol, string.Empty, start, end, rawCurrency, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Price fetch cancelled for listing {ListingId} provider {Provider} symbol {Symbol}.",
                listing.Id, symbol.Provider, symbol.Symbol);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogDebug(ex, "Price fetch cancelled or timed out for listing {ListingId} provider {Provider} symbol {Symbol}; trying the next source.",
                listing.Id, symbol.Provider, symbol.Symbol);
            await symbolRepository.RecordFetchResult(symbol.Id, null, ex.Message, null, ct);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Price fetch failed for listing {ListingId} provider {Provider} symbol {Symbol}",
                listing.Id, symbol.Provider, symbol.Symbol);
            await symbolRepository.RecordFetchResult(symbol.Id, null, ex.Message, null, ct);
            return false;
        }

        if (prices.Count == 0)
        {
            await symbolRepository.RecordFetchResult(symbol.Id, null, "No price data returned", null, ct);
            return false;
        }

        var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, rawCurrencyName, prices);

        if (quotes.Count == 0)
            return false;

        await StoreAsync(listing.Id, symbol.Provider, quotes, ct);
        await symbolRepository.RecordFetchResult(
            symbol.Id, DateTimeOffset.UtcNow, null, DateOnly.FromDateTime(start), ct);
        return true;
    }

    // A day that already has a price keeps it, whichever source or person it came from. The one exception is this
    // source's own price fetched before that UTC day was over: it can be an unfinished price from trading hours.
    private async Task StoreAsync(long listingId, MarketDataProvider provider, IReadOnlyList<PriceQuote> quotes, CancellationToken ct)
    {
        var stored = await priceQuoteRepository.GetRange(
            listingId,
            PriceQuoteCoverage.DayStart(quotes.Min(q => q.PriceTime.Date)),
            PriceQuoteCoverage.DayEnd(quotes.Max(q => q.PriceTime.Date)),
            ct);
        var finalDays = stored
            .Where(q => q.Provider != provider
                || q.QuoteType != PriceQuoteType.EndOfDay
                || q.FetchedAt.UtcDateTime.Date > q.PriceTime.UtcDateTime.Date)
            .Select(q => q.PriceTime.Date)
            .ToHashSet();

        var storable = quotes.Where(q => !finalDays.Contains(q.PriceTime.Date)).ToList();
        if (storable.Count > 0)
            await priceQuoteRepository.UpsertRange(storable, ct);
    }
}