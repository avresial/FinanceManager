using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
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
        var fetchKey = $"INVEST_FETCH_{listing.Id}";
        var fetchLock = _fetchLocks.GetOrAdd(fetchKey, _ => new SemaphoreSlim(1, 1));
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

        if (prices.Count == 0)
        {
            await symbolRepository.RecordFetchResult(symbol.Id, null, "No price data returned", ct);
            return false;
        }

        var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, rawCurrencyName, prices);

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

        await symbolRepository.RecordFetchResult(symbol.Id, DateTimeOffset.UtcNow, null, ct);
        if (gapsOnly)
            await symbolRepository.RecordPricesAsked(symbol.Id, DateOnly.FromDateTime(start), DateTimeOffset.UtcNow, ct);
        return true;
    }
}