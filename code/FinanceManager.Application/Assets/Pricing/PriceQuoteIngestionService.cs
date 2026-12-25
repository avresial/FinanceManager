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
    private static readonly TimeSpan _failedFetchCooldown = TimeSpan.FromMinutes(15);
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

        if (!listing.MarketDataSymbols.Any(s => s.IsEnabled))
        {
            logger.LogDebug("Listing {ListingId} has no enabled market-data symbol; cannot fetch prices", listing.Id);
            return;
        }

        var requestedEnd = end;

        // One lock per listing serialises every provider symbol for the same instrument.
        var fetchKey = $"INVEST_FETCH_{listing.Id}";
        var fetchLock = _fetchLocks.GetOrAdd(fetchKey, _ => new SemaphoreSlim(1, 1));
        await fetchLock.WaitAsync(ct);
        try
        {
            // Re-check after acquiring the lock so a concurrent fetch isn't repeated.
            var existing = await priceQuoteRepository.GetRange(
                listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(end), ct);
            // The listing was loaded before the lock, so its symbols may not show what that fetch asked for.
            var symbols = PriceQuoteCoverage
                .SourcesToAsk(existing, await symbolRepository.GetByListing(listing.Id, ct), start, end)
                .OrderBy(s => priceSource.SupportsProviderSelection ? priceSource.GetPriority(s.Provider) : 0)
                .ThenByDescending(s => s.IsPrimary)
                .ThenBy(s => s.Id)
                .ToList();

            if (!priceSource.SupportsProviderSelection)
                symbols = symbols.Take(1).ToList();

            // Filling a gap asks for everything up to today. A working source then always has something to
            // return, so an empty answer still means a failure and not merely "no price on that holiday".
            if (existing.Count > 0)
                end = PriceQuoteCoverage.LastRequestableDay(DateTime.UtcNow);

            foreach (var symbol in symbols)
            {
                if (!await TryFetchFromSymbolAsync(listing, symbol, start, end, ct))
                    continue;

                // A source with a short history answers without filling an old gap; then the next one is asked too.
                existing = await priceQuoteRepository.GetRange(
                    listing.Id, PriceQuoteCoverage.DayStart(start), PriceQuoteCoverage.DayEnd(requestedEnd), ct);
                if (!PriceQuoteCoverage.HasLongGap(existing, start, requestedEnd))
                    return;
            }
        }
        finally
        {
            fetchLock.Release();
        }
    }

    /// <summary>Returns true when quotes were stored from <paramref name="symbol"/>; false moves on to the next source.</summary>
    private async Task<bool> TryFetchFromSymbolAsync(
        AssetListing listing,
        MarketDataSymbol symbol,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        // A switched-off provider is not a failed one: recording a failure would mark the symbol as broken
        // and keep it in cooldown after the service is switched on again.
        if (!(await configService.GetServiceAsync(symbol.Provider.ToString(), ct)).IsEnabled)
            return false;

        if (symbol.LastError is not null && DateTimeOffset.UtcNow - symbol.UpdatedAt < _failedFetchCooldown)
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

        // Only a request that runs through today can be remembered as "every day since". It also repeats the days
        // asked for earlier, so that two charts with different start dates do not take turns asking.
        var isRemembered = end == PriceQuoteCoverage.LastRequestableDay(DateTime.UtcNow);
        if (isRemembered && PriceQuoteCoverage.AskedFrom(symbol) is DateTime askedFrom && askedFrom < start)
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
            symbol.Id, DateTimeOffset.UtcNow, null, isRemembered ? DateOnly.FromDateTime(start) : null, ct);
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