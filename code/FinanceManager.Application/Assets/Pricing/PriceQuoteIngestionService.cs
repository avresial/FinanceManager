using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.Extensions.Caching.Memory;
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
    ILogger<PriceQuoteIngestionService> logger,
    IMemoryCache cache) : IPriceQuoteIngestionService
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
        end = MarketCalendar.LastMarketDay(end);

        var symbols = listing.MarketDataSymbols
            .Where(s => s.IsEnabled)
            .OrderBy(s => priceSource.SupportsProviderSelection ? priceSource.GetPriority(s.Provider) : 0)
            .ThenByDescending(s => s.IsPrimary)
            .ThenBy(s => s.Id)
            .ToList();

        if (symbols.Count == 0)
        {
            logger.LogDebug("Listing {ListingId} has no enabled market-data symbol; cannot fetch prices", listing.Id);
            return;
        }

        if (!priceSource.SupportsProviderSelection)
            symbols = [symbols[0]];

        // One lock per listing serialises every provider symbol for the same instrument.
        var fetchLock = _fetchLocks.GetOrAdd(FetchKey(listing.Id), _ => new SemaphoreSlim(1, 1));
        await fetchLock.WaitAsync(ct);
        try
        {
            // Re-check after acquiring the lock so a concurrent fetch isn't repeated.
            var existing = await priceQuoteRepository.GetRange(
                listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);
            if (!PriceQuoteCoverage.NeedsFetch(existing, start.Date, end.Date))
            {
                await FillGapAsync(listing, existing, start, ct);
                return;
            }

            foreach (var symbol in symbols)
            {
                if (await TryFetchFromSymbolAsync(listing, symbol, start, end, ct))
                    return;
            }
        }
        finally
        {
            fetchLock.Release();
        }
    }

    /// <summary>Sends at most one request for the days missing between stored prices, to a source next to a gap.</summary>
    private async Task FillGapAsync(AssetListing listing, IReadOnlyList<PriceQuote> existing, DateTime start, CancellationToken ct)
    {
        // Without provider selection the source of a price is unknown.
        if (!priceSource.SupportsProviderSelection) return;

        // The listing was loaded before the lock, so its symbols may not show what a concurrent call asked for.
        foreach (var symbol in PriceGaps.SourcesToAsk(existing, await symbolRepository.GetByListing(listing.Id, ct)))
        {
            if (!(await configService.GetServiceAsync(symbol.Provider.ToString(), ct)).IsEnabled) continue;

            // The request runs through today, so it can be remembered as "every day since", and a working source has
            // something to return even if the only missing day is a holiday. It repeats the days asked for earlier, so
            // that charts with different starts do not take turns asking.
            if (PriceGaps.AskedFrom(symbol) is DateTime askedFrom && askedFrom < start) start = askedFrom;
            await TryFetchFromSymbolAsync(listing, symbol, start, MarketCalendar.LastMarketDay(DateTime.UtcNow), ct, gapsOnly: true);
            return;
        }
    }

    public async Task<MissingDaysAnswer> FetchMissingDaysAsync(
        AssetListing listing, MarketDataProvider provider, IReadOnlyCollection<DateOnly> days, CancellationToken ct = default)
    {
        var first = days.Min().ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var last = days.Max().ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var fetchLock = _fetchLocks.GetOrAdd(FetchKey(listing.Id), _ => new SemaphoreSlim(1, 1));
        await fetchLock.WaitAsync(ct);
        try
        {
            // The list of missing days can be hours old by now, so days that got a price since then are left out.
            var stored = await priceQuoteRepository.GetRange(listing.Id, PriceQuoteCoverage.DayStart(first), PriceQuoteCoverage.DayEnd(last), ct);
            var priced = stored.Where(q => q.Price > 0).BestPerDay();
            var missing = days.Where(day => !priced.ContainsKey(day.ToDateTime(TimeOnly.MinValue))).ToHashSet();
            var filled = days.Count - missing.Count;
            if (missing.Count == 0) return new(MissingDaysOutcome.Answered, filled);

            var symbol = (await symbolRepository.GetByListing(listing.Id, ct))
                .Where(s => s.IsEnabled && s.Provider == provider)
                .OrderByDescending(s => s.IsPrimary).ThenBy(s => s.Id)
                .FirstOrDefault();
            if (symbol is null) return new(MissingDaysOutcome.NoSymbol, filled);
            if (!(await configService.GetServiceAsync(provider.ToString(), ct)).IsEnabled) return new(MissingDaysOutcome.SourceUnavailable, filled);
            // A regular update that met the limit pauses the symbol, but says nothing about the symbol itself.
            if (PriceQuoteCoverage.FailedRecently(symbol) && symbol.LastError != PriceQuoteCoverage.LimitReachedError)
                return new(MissingDaysOutcome.FailedRecently, filled);

            var rawCurrencyName = string.IsNullOrWhiteSpace(symbol.Currency) ? listing.TradingCurrency : symbol.Currency;
            if (string.IsNullOrWhiteSpace(rawCurrencyName)) return new(MissingDaysOutcome.NoCurrency, filled);

            // One request covers all days. Like a gap request (A11) it runs through today, so the answer can be remembered
            // and a working source has something to return even if every missing day is a holiday.
            var start = missing.Min().ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            if (PriceGaps.AskedFrom(symbol) is DateTime askedFrom && askedFrom < start) start = askedFrom;
            var end = MarketCalendar.LastMarketDay(DateTime.UtcNow);
            var rawCurrency = await currencyRepository.GetOrAdd(rawCurrencyName, rawCurrencyName, ct);
            var series = await priceSource.ReadDailySeries(provider, symbol.Symbol, string.Empty, start, end, rawCurrency, ct);

            switch (series.Status)
            {
                case StockPriceSeriesStatus.RateLimited: return new(MissingDaysOutcome.LimitReached, filled, true, series.RetryAfter, series.KeepPace);
                case StockPriceSeriesStatus.Unavailable: return new(MissingDaysOutcome.SourceUnavailable, filled);
                case StockPriceSeriesStatus.Rejected:
                    await symbolRepository.RecordFetchResult(symbol.Id, null, "The source does not serve this symbol", ct);
                    return new(MissingDaysOutcome.SymbolRejected, filled, true);
                case StockPriceSeriesStatus.Failed:
                    await symbolRepository.RecordFetchResult(symbol.Id, null, "The price request failed", ct);
                    return new(MissingDaysOutcome.SourceFailed, filled, true);
            }

            if (series.Prices.Count == 0)
            {
                await symbolRepository.RecordFetchResult(symbol.Id, null, "No price data returned", ct);
                return new(MissingDaysOutcome.Answered, filled, true);
            }

            var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, rawCurrencyName, series.Prices)
                .Where(q => missing.Contains(DateOnly.FromDateTime(q.PriceTime.UtcDateTime))).ToList();
            if (quotes.Count > 0)
            {
                try
                {
                    if ((await priceQuoteRepository.UpsertFetched(symbol, quotes, ct)).Count == 0)
                        return new(MissingDaysOutcome.Changed, filled, true);
                }
                catch (AssetChangeRefusedException exception)
                {
                    logger.LogInformation(exception, "Price save for listing {ListingId} collided with a catalog change or another save.", listing.Id);
                    return new(MissingDaysOutcome.Changed, filled, true);
                }

                ListingPriceVersion.Renew(cache, listing.Id);
            }

            // A source with a short history leaves out the first days. That says nothing about them, so they do not count as asked.
            var answeredFrom = series.Prices.Min(price => price.Date.Date);
            if (answeredFrom <= start.AddDays(PriceQuoteCoverage.FetchLookbackDays)) answeredFrom = start;

            // The prices are saved, so a stop from here on must not leave them uncounted.
            await symbolRepository.RecordFetchResult(symbol.Id, DateTimeOffset.UtcNow, null, CancellationToken.None);
            await symbolRepository.RecordPricesAsked(symbol.Id, DateOnly.FromDateTime(answeredFrom), DateTimeOffset.UtcNow, CancellationToken.None);
            return new(MissingDaysOutcome.Answered, filled + quotes.Count, true);
        }
        finally
        {
            fetchLock.Release();
        }
    }

    private static string FetchKey(long listingId) => $"INVEST_FETCH_{listingId}";

    /// <summary>Returns false to try the next source. A refused save ends the fetch, because the sources or prices read before it are out of date.</summary>
    private async Task<bool> TryFetchFromSymbolAsync(
        AssetListing listing,
        MarketDataSymbol symbol,
        DateTime start,
        DateTime end,
        CancellationToken ct,
        bool gapsOnly = false)
    {
        // A switched-off provider is not a failed one: recording a failure would mark the symbol as broken
        // and keep it in cooldown after the service is switched on again.
        if (!(await configService.GetServiceAsync(symbol.Provider.ToString(), ct)).IsEnabled)
            return false;

        if (PriceQuoteCoverage.FailedRecently(symbol))
        {
            logger.LogDebug(
                "Skipping price fetch for listing {ListingId} provider {Provider}: last attempt failed at {UpdatedAt}.",
                listing.Id, symbol.Provider, symbol.UpdatedAt);
            return false;
        }

        var rawCurrencyName = string.IsNullOrWhiteSpace(symbol.Currency) ? listing.TradingCurrency : symbol.Currency;
        if (string.IsNullOrWhiteSpace(rawCurrencyName))
        {
            logger.LogWarning(
                "Skipping price fetch for listing {ListingId} provider {Provider}: neither symbol nor listing currency is configured.",
                listing.Id,
                symbol.Provider);
            return false;
        }

        var rawCurrency = await currencyRepository.GetOrAdd(rawCurrencyName, rawCurrencyName, ct);

        StockPriceSeries series;
        try
        {
            series = priceSource.SupportsProviderSelection
                ? await priceSource.ReadDailySeries(symbol.Provider, symbol.Symbol, string.Empty, start, end, rawCurrency, ct)
                : StockPriceSeries.Ok(await priceSource.GetDailySeries(symbol.Symbol, string.Empty, start, end, rawCurrency, ct));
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
            await symbolRepository.RecordFetchResult(symbol.Id, null, ex.Message, ct);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Price fetch failed for listing {ListingId} provider {Provider} symbol {Symbol}",
                listing.Id, symbol.Provider, symbol.Symbol);
            await symbolRepository.RecordFetchResult(symbol.Id, null, ex.Message, ct);
            return false;
        }

        if (series.Prices.Count == 0)
        {
            var error = series.Status == StockPriceSeriesStatus.RateLimited ? PriceQuoteCoverage.LimitReachedError : "No price data returned";
            await symbolRepository.RecordFetchResult(symbol.Id, null, error, ct);
            return false;
        }

        var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, rawCurrencyName, series.Prices);

        if (quotes.Count == 0)
            return false;

        if (gapsOnly)
        {
            var stored = await priceQuoteRepository.GetRange(listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);
            quotes = PriceGaps.SelectStorable(stored, quotes, symbol);
        }

        if (quotes.Count > 0)
        {
            try
            {
                if ((await priceQuoteRepository.UpsertFetched(symbol, quotes, ct)).Count == 0)
                {
                    logger.LogInformation("Prices for listing {ListingId} were not saved: source {Symbol} changed during the fetch.", listing.Id, symbol.Symbol);
                    // The next call reads the current sources. Going on would ask only the sources known before the change.
                    return true;
                }
            }
            catch (AssetChangeRefusedException exception)
            {
                logger.LogInformation(exception, "Price save for listing {ListingId} collided with a catalog change or another save.", listing.Id);
                // The caller can re-read the stored prices. A write conflict is not a failure of this source.
                return true;
            }

            ListingPriceVersion.Renew(cache, listing.Id);
        }

        // A disconnected caller must not leave the shared fetch records behind a committed quote.
        var bookkeepingToken = quotes.Count > 0 ? CancellationToken.None : ct;
        await symbolRepository.RecordFetchResult(symbol.Id, DateTimeOffset.UtcNow, null, bookkeepingToken);
        if (gapsOnly)
            await symbolRepository.RecordPricesAsked(symbol.Id, DateOnly.FromDateTime(start), DateTimeOffset.UtcNow, bookkeepingToken);
        return true;
    }
}