using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.MoneyFlow;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using static FinanceManager.Application.Assets.Pricing.PriceQuoteCoverage;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Prices an <see cref="AssetListing"/> on the new asset model. Serves cached
/// <see cref="PriceQuote"/> rows first, asks <see cref="IPriceQuoteIngestionService"/> to fetch
/// when data is missing, and converts the stored quote to the target currency.
/// </summary>
public class InvestmentPriceProvider(
    IAssetListingRepository listingRepository,
    IPriceQuoteRepository priceQuoteRepository,
    IPriceQuoteIngestionService quoteIngestion,
    ICurrencyRepository currencyRepository,
    ICurrencyExchangeService currencyExchangeService,
    IMemoryCache cache,
    ILogger<InvestmentPriceProvider> logger,
    IGuestSessionAccessor? guestSessionAccessor = null) : IInvestmentPriceProvider
{
    private static readonly TimeSpan _cacheTtl = TimeSpan.FromMinutes(60);
    private const int _maxListingDaysPerRead = 16_000;
    private const int _maxListingsPerRead = 300;

    public async Task<decimal> GetPricePerUnitAsync(long assetListingId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default) =>
        await GetPricePerUnitResultAsync(assetListingId, targetCurrency, asOf, ct) is InvestmentPriceResult.Success(var price)
            ? price
            : 0m;

    public async Task<decimal> GetPriceInTargetCurrencyAsync(long assetListingId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default) =>
        await ResolvePriceAsync(assetListingId, targetCurrency, asOf, ct, allowUsdFallback: false) is InvestmentPriceResult.Success(var price)
            ? price
            : 0m;

    public Task<InvestmentPriceResult> GetPricePerUnitResultAsync(
        long assetListingId,
        Currency targetCurrency,
        DateTime asOf,
        CancellationToken ct = default) =>
        ResolvePriceAsync(assetListingId, targetCurrency, asOf, ct, allowUsdFallback: true);

    private async Task<InvestmentPriceResult> ResolvePriceAsync(
        long assetListingId,
        Currency targetCurrency,
        DateTime asOf,
        CancellationToken ct, bool allowUsdFallback, PointPriceBatch? batch = null,
        IReadOnlyDictionary<string, decimal>? closingRates = null)
    {
        ct.ThrowIfCancellationRequested();
        if (assetListingId <= 0) return new InvestmentPriceResult.NotFound();

        // Cache-first: a hit must not depend on any repository I/O.
        var cacheKey = CacheKey(assetListingId, targetCurrency, asOf);
        if (cache.TryGetValue(cacheKey, out decimal cached)) return new InvestmentPriceResult.Success(cached);

        if (batch is not null && batch.Keys.GetValueOrDefault(assetListingId) == cacheKey
            && batch.Quotes.TryGetValue(assetListingId, out var stored))
            return await ConvertAndCacheAsync(stored, targetCurrency, asOf, cacheKey, ct, allowUsdFallback, batch.Currencies, closingRates);

        var listing = await listingRepository.Get(assetListingId, ct);
        if (listing is null) return new InvestmentPriceResult.NotFound();

        // Exchanges are closed at the weekend, so a Saturday/Sunday "as of" is priced from that
        // week's Friday close rather than from dates no provider will ever publish.
        var priceDate = MarketCalendar.LastMarketDay(asOf);

        var quote = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayEnd(priceDate), cancellationToken: ct);
        if (quote is null)
        {
            await quoteIngestion.FetchAndStoreAsync(listing, priceDate.AddDays(-FetchLookbackDays), priceDate, ct);
            cacheKey = CacheKey(assetListingId, targetCurrency, asOf);
            quote = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayEnd(priceDate), cancellationToken: ct);
        }

        if (quote is null) return new InvestmentPriceResult.NotFound();

        return await ConvertAndCacheAsync(quote, targetCurrency, asOf, cacheKey, ct, allowUsdFallback, closingRates: closingRates);
    }

    public async Task<IReadOnlyDictionary<long, decimal>> GetPricesPerUnitAsync(
        IReadOnlyList<long> listingIds, Currency targetCurrency, DateTime asOf, bool allowUsdFallback, CancellationToken ct = default)
    {
        Dictionary<long, decimal> prices = new(listingIds.Count);
        PointPriceBatch? batch = null;
        var checkedMisses = false;
        foreach (var id in listingIds)
        {
            ct.ThrowIfCancellationRequested();
            if (id > 0 && cache.TryGetValue(CacheKey(id, targetCurrency, asOf), out decimal cached))
            {
                prices[id] = cached;
                continue;
            }

            if (!checkedMisses && listingIds.Count > 1)
            {
                checkedMisses = true;
                batch = await LoadPointPricesAsync(listingIds, targetCurrency, asOf, ct);
            }

            prices[id] = await ResolvePriceAsync(id, targetCurrency, asOf, ct, allowUsdFallback, batch) is InvestmentPriceResult.Success(var price)
                ? price
                : 0m;
        }
        return prices;
    }

    private async Task<PointPriceBatch?> LoadPointPricesAsync(
        IReadOnlyList<long> listingIds, Currency currency, DateTime asOf, CancellationToken ct)
    {
        Dictionary<long, string> keys = [];
        foreach (var id in listingIds)
        {
            if (id <= 0) continue;

            var key = CacheKey(id, currency, asOf);
            if (!cache.TryGetValue(key, out _))
                keys[id] = key;
        }

        if (keys.Count < 2) return null;

        var quotes = await priceQuoteRepository.GetLatestOnOrBefore(keys.Keys, DayEnd(MarketCalendar.LastMarketDay(asOf)), ct);
        return new PointPriceBatch(keys, quotes);
    }

    private sealed record PointPriceBatch(Dictionary<long, string> Keys, IReadOnlyDictionary<long, PriceQuote> Quotes)
    {
        public Dictionary<string, Currency> Currencies { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyDictionary<(long ListingId, DateTime Date), decimal>> GetStoredPricesPerUnitAsync(
        IReadOnlyCollection<(long ListingId, DateTime Date)> requests,
        Currency targetCurrency,
        CancellationToken ct = default)
    {
        Dictionary<(long ListingId, DateTime Date), decimal> prices = [];
        List<(long ListingId, DateTime AsOf, DateTime PriceDate, string CacheKey)> pending = [];
        foreach (var (listingId, date) in requests.Where(request => request.ListingId > 0))
        {
            var asOf = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
            var cacheKey = CacheKey(listingId, targetCurrency, asOf);
            if (cache.TryGetValue(cacheKey, out decimal cached))
                prices[(listingId, asOf)] = cached;
            else
                pending.Add((listingId, asOf, MarketCalendar.LastMarketDay(asOf), cacheKey));
        }

        if (pending.Count == 0) return prices;

        var start = DayStart(pending.Min(request => request.PriceDate).AddDays(-FetchLookbackDays));
        var quotes = (await priceQuoteRepository.GetRangeBestFirst(
                [.. pending.Select(request => request.ListingId).Distinct()],
                start,
                DayEnd(pending.Max(request => request.PriceDate)),
                ct))
            .ToLookup(quote => quote.AssetListingId);

        Dictionary<long, PriceQuote?> olderQuotes = [];
        Dictionary<string, Currency> currencies = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (listingId, asOf, priceDate, cacheKey) in pending)
        {
            // Cached currencies and rates answer without looking at the token.
            ct.ThrowIfCancellationRequested();
            var quote = quotes[listingId].FirstOrDefault(quote => quote.PriceTime <= DayEnd(priceDate));
            // Nothing in the loaded range means the latest quote is older than it, the same one for every such day.
            if (quote is null && !olderQuotes.TryGetValue(listingId, out quote))
                olderQuotes[listingId] = quote = await priceQuoteRepository.GetLatestOnOrBefore(listingId, start.AddTicks(-1), cancellationToken: ct);

            if (quote is null) continue;

            // A day without any price makes the whole valuation unavailable, so converting the rest would be wasted.
            if (await ConvertAndCacheAsync(quote, targetCurrency, asOf, cacheKey, ct, allowUsdFallback: true, currencies)
                is not InvestmentPriceResult.Success(var price))
                break;

            prices[(listingId, asOf)] = price;
        }

        return prices;
    }

    // One read per day that takes only the latest quote of each listing: one read over all days would load every quote between them.
    public async Task<IReadOnlyDictionary<(long ListingId, DateTime Date), decimal>> GetStoredPricesInTargetCurrencyAsync(
        IReadOnlyCollection<(long ListingId, DateTime Date)> requests,
        Currency targetCurrency,
        CancellationToken ct = default)
    {
        Dictionary<(long ListingId, DateTime Date), decimal> prices = [];
        foreach (var day in requests.Where(request => request.ListingId > 0).GroupBy(request => request.Date))
        {
            ct.ThrowIfCancellationRequested();
            Dictionary<long, string> missing = [];
            foreach (var (listingId, date) in day)
            {
                var cacheKey = CacheKey(listingId, targetCurrency, date);
                if (cache.TryGetValue(cacheKey, out decimal cached)) prices[(listingId, date)] = cached;
                else missing[listingId] = cacheKey;
            }
            if (missing.Count == 0) continue;

            var quotes = await priceQuoteRepository.GetLatestOnOrBefore(missing.Keys, DayEnd(MarketCalendar.LastMarketDay(day.Key)), ct);
            foreach (var (listingId, quote) in quotes)
            {
                if (quote.Price <= 0m || !string.Equals(quote.Currency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase)) continue;
                prices[(listingId, day.Key)] = quote.Price;
                cache.Set(missing[listingId], quote.Price, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _cacheTtl });
            }
        }
        return prices;
    }

    // Guest databases reuse listing ids but contain independently seeded quotes.
    private string CacheKey(long assetListingId, Currency targetCurrency, DateTime asOf)
    {
        var cacheScope = guestSessionAccessor?.IsGuest == true
            ? $"GUEST_{guestSessionAccessor.GuestUserId}_"
            : string.Empty;
        return $"INVEST_PRICE_{cacheScope}{targetCurrency.ShortName}_{asOf:yyyyMMdd}_{assetListingId}_{ListingPriceVersion.Get(cache, assetListingId)}";
    }

    private async Task<InvestmentPriceResult> ConvertAndCacheAsync(
        PriceQuote quote,
        Currency targetCurrency,
        DateTime asOf,
        string cacheKey,
        CancellationToken ct,
        bool allowUsdFallback,
        Dictionary<string, Currency>? currencies = null,
        IReadOnlyDictionary<string, decimal>? closingRates = null)
    {
        var (result, direct) = await ConvertAsync(quote.Price, quote.Currency, targetCurrency, asOf, ct, allowUsdFallback, currencies);
        ct.ThrowIfCancellationRequested();

        // A series may use a prior rate for the actual closing quote. Never cache it as an exact point.
        if (result is InvestmentPriceResult.NotYetPublished && closingRates is not null && closingRates.TryGetValue(quote.Currency, out var rate))
            return Priced(quote.Price * rate);

        // A USD-fallback value is not denominated in the target currency, so caching it under the
        // target-currency key would serve mislabelled amounts for the whole TTL. A pending current-
        // day rate returns above without a numeric fallback.
        if (result is InvestmentPriceResult.Success(var price) && direct)
            cache.Set(cacheKey, price, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _cacheTtl });

        return result;
    }

    public async Task<IReadOnlyDictionary<DateTime, PriceQuote>> GetNativePriceSeriesAsync(
        long assetListingId,
        DateTime start,
        DateTime end,
        CancellationToken ct = default)
    {
        if (assetListingId <= 0 || start == default || end == default || end < start)
            return new Dictionary<DateTime, PriceQuote>();

        var listing = await listingRepository.Get(assetListingId, ct);
        if (listing is null) return new Dictionary<DateTime, PriceQuote>();

        var startDate = start.Date;
        var endDate = end.Date;

        var existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        if (IsPriceMissing(existing, listing.MarketDataSymbols, startDate, endDate))
        {
            await quoteIngestion.FetchAndStoreAsync(listing, startDate, endDate, ct);
            existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        }

        var latestKnown = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayStart(startDate), cancellationToken: ct);
        return CarryQuotesForward(existing, latestKnown, startDate, endDate, ct);
    }

    private static IReadOnlyDictionary<DateTime, PriceQuote> CarryQuotesForward(
        IEnumerable<PriceQuote> existing, PriceQuote? latestKnown, DateTime startDate, DateTime endDate, CancellationToken ct)
    {
        var bestByDate = existing.BestPerDay();

        var series = new Dictionary<DateTime, PriceQuote>();
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            ct.ThrowIfCancellationRequested();
            if (bestByDate.TryGetValue(date, out var todayQuote))
                latestKnown = todayQuote;
            if (latestKnown is not null) series[date] = latestKnown;
        }
        return series;
    }

    public async Task<IReadOnlyDictionary<DateTime, decimal>> GetPricePerUnitSeriesAsync(
        long assetListingId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default)
    {
        var quotes = await GetNativePriceSeriesAsync(assetListingId, start, end, ct);
        return await ConvertPriceSeriesAsync(assetListingId, targetCurrency, start, end, quotes, ct);
    }

    public Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>>> GetNativePriceSeriesAsync(
        IReadOnlyList<long> listingIds, DateTime start, DateTime end, CancellationToken ct = default) =>
        LoadSeriesAsync(
            listingIds, start, end, null,
            id => GetNativePriceSeriesAsync(id, start, end, ct),
            (_, quotes, _) => Task.FromResult(quotes), ct);

    public Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetPricePerUnitSeriesAsync(
        IReadOnlyList<long> listingIds, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default) =>
        LoadSeriesAsync(
            listingIds, start, end, targetCurrency,
            id => GetPricePerUnitSeriesAsync(id, targetCurrency, start, end, ct),
            (id, quotes, closing) => ConvertPriceSeriesAsync(id, targetCurrency, start, end, quotes, ct, closing), ct);

    private async Task<IReadOnlyDictionary<long, T>> LoadSeriesAsync<T>(
        IReadOnlyList<long> listingIds, DateTime start, DateTime end, Currency? targetCurrency, Func<long, Task<T>> readSingle,
        Func<long, IReadOnlyDictionary<DateTime, PriceQuote>, PointPriceBatch?, Task<T>> useStored, CancellationToken ct)
    {
        Dictionary<long, T> series = new(listingIds.Count);
        if (listingIds.Count <= 1 || start == default || end == default || end < start)
        {
            foreach (var id in listingIds)
                series[id] = await readSingle(id);
            return series;
        }

        var startDate = start.Date;
        var endDate = end.Date;
        // Bound the quote materialization for long windows while retaining one batch for short charts.
        var days = (endDate - startDate).Days + 1;
        var batchSize = Math.Clamp(_maxListingDaysPerRead / days, 1, _maxListingsPerRead);
        foreach (var ids in listingIds.Chunk(batchSize))
        {
            ct.ThrowIfCancellationRequested();
            if (ids.Length == 1)
            {
                series[ids[0]] = await readSingle(ids[0]);
                continue;
            }

            var versions = ids.Distinct().ToDictionary(id => id, id => ListingPriceVersion.Get(cache, id));
            var listings = (await listingRepository.GetByIdsWithMarketDataSymbols(ids, ct)).ToDictionary(l => l.Id);
            var quotes = (await priceQuoteRepository.GetRangeBestFirstWithSources(ids, DayStart(startDate), DayEnd(endDate), ct))
                .ToLookup(q => q.AssetListingId);
            var opening = await priceQuoteRepository.GetLatestOnOrBefore(ids, DayStart(startDate), ct);
            var closing = targetCurrency is null ? null : await LoadPointPricesAsync(ids, targetCurrency, end, ct);

            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                var existing = quotes[id].ToList();
                // A concurrent quote update or a coverage gap goes through the original single-listing read and fetch.
                if (!listings.TryGetValue(id, out var listing) || versions[id] != ListingPriceVersion.Get(cache, id)
                    || IsPriceMissing(existing, listing.MarketDataSymbols, startDate, endDate))
                {
                    series[id] = await readSingle(id);
                    continue;
                }

                var native = CarryQuotesForward(existing, opening.GetValueOrDefault(id), startDate, endDate, ct);
                series[id] = await useStored(id, native, closing);
            }
        }
        return series;
    }

    private async Task<IReadOnlyDictionary<DateTime, decimal>> ConvertPriceSeriesAsync(
        long assetListingId, Currency targetCurrency, DateTime start, DateTime end,
        IReadOnlyDictionary<DateTime, PriceQuote> quotes, CancellationToken ct, PointPriceBatch? closing = null)
    {
        if (quotes.Count == 0) return new Dictionary<DateTime, decimal>();

        var startDate = start.Date;
        var endDate = end.Date;

        // Prefetch FX rates once per distinct source currency over the whole range instead of
        // issuing one (uncached) conversion per day inside the loop.
        var ratesByCurrency = new Dictionary<string, Dictionary<DateTime, decimal>>(StringComparer.OrdinalIgnoreCase);
        var sourceCurrencyNames = quotes.Values
            .Select(q => q.Currency)
            .Where(name => !string.Equals(name, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var fxStart = new RateCalculationPeriod(startDate, endDate).FxStart;
        var closingFxStart = new RateCalculationPeriod(endDate, endDate).FxStart;
        Dictionary<string, decimal> closingRates = new(StringComparer.OrdinalIgnoreCase);
        foreach (var name in sourceCurrencyNames)
        {
            ct.ThrowIfCancellationRequested();
            var fromCurrency = await currencyRepository.GetOrAdd(name, name, ct);
            var rates = await currencyExchangeService.GetExchangeRateAsync(fromCurrency, targetCurrency, fxStart, endDate, ct);
            ratesByCurrency[name] = CurrencyRateSeries.FillGaps(rates, fxStart, endDate);
            // Bound the closing fallback even when the displayed history spans years.
            var latest = rates.Where(r => r.Date.Date >= closingFxStart && r.Date.Date <= endDate && r.Value > 0m)
                .OrderByDescending(r => r.Date).FirstOrDefault();
            if (latest.Value is decimal rate) closingRates[name] = rate;
        }

        var series = new Dictionary<DateTime, decimal>((endDate - startDate).Days + 1);
        foreach (var (date, latestKnown) in quotes)
        {
            ct.ThrowIfCancellationRequested();
            // Days whose rate is still unknown after prefetch + gap filling are skipped rather
            // than resolved individually: a per-day fallback multiplies the full provider chain
            // by the range length and is what pushed chart requests past the client timeout.
            decimal converted = 0m;
            if (string.Equals(latestKnown.Currency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
                converted = latestKnown.Price;
            else if (ratesByCurrency.TryGetValue(latestKnown.Currency, out var rateMap) && rateMap.TryGetValue(date, out var rate))
                converted = latestKnown.Price * rate;

            if (converted > 0)
                series[date] = converted;
        }

        // Prefer exact FX and the point path's market-day quote. A missing quote stays missing.
        if (await ResolvePriceAsync(assetListingId, targetCurrency, end, ct, allowUsdFallback: false, closing, closingRates)
            is InvestmentPriceResult.Success(var price))
            series[endDate] = price;
        else
            series.Remove(endDate);

        return series;
    }

    public async Task<bool> EnsureQuotesAsync(long assetListingId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        if (assetListingId <= 0 || start == default || end == default || end < start)
            return false;

        var listing = await listingRepository.Get(assetListingId, ct);
        if (listing is null) return false;

        var startDate = start.Date;
        var endDate = end.Date;

        // A window with no trading day at all — a weekend restart of the startup backfill — is
        // served by the last close before it. Reporting it as uncovered would make every listing
        // look like a gap and send the whole portfolio through the provider chain for nothing.
        if (!MarketCalendar.HasMarketDay(startDate, endDate))
            return await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayEnd(endDate), cancellationToken: ct) is not null;

        // Coverage check before the fetch path, mirroring GetPricePerUnitSeriesAsync: an
        // already-covered listing skips the per-symbol lock and the provider chain entirely.
        var existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        if (!IsPriceMissing(existing, listing.MarketDataSymbols, startDate, endDate))
            return existing.Count > 0;

        await quoteIngestion.FetchAndStoreAsync(listing, startDate, endDate, ct);

        existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        return existing.Count > 0;
    }

    // Direct is false when the returned value is the USD fallback (i.e. not denominated in
    // targetCurrency); such values must not be cached under the target currency. A non-positive
    // converted price is reported as NotFound.
    private async Task<(InvestmentPriceResult Result, bool Direct)> ConvertAsync(
        decimal price,
        string sourceCurrencyName,
        Currency targetCurrency,
        DateTime date,
        CancellationToken ct, bool allowUsdFallback = true,
        Dictionary<string, Currency>? currencies = null)
    {
        if (price <= 0) return (new InvestmentPriceResult.NotFound(), true);
        if (string.Equals(sourceCurrencyName, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
            return (new InvestmentPriceResult.Success(price), true);

        if (date > DateTime.UtcNow) date = DateTime.UtcNow;
        if (currencies?.GetValueOrDefault(sourceCurrencyName) is not Currency sourceCurrency)
        {
            sourceCurrency = await currencyRepository.GetOrAdd(sourceCurrencyName, sourceCurrencyName, ct);
            currencies?.Add(sourceCurrencyName, sourceCurrency);
        }

        var rateResult = await currencyExchangeService.GetExchangeRateResultAsync(sourceCurrency, targetCurrency, date.Date, ct);
        if (rateResult is CurrencyExchangeRateResult.Success(var rate)) return (Priced(price * rate), true);

        if (rateResult is CurrencyExchangeRateResult.NotYetPublished pending)
        {
            logger.LogInformation("{Message}", pending.Message);
            return (new InvestmentPriceResult.NotYetPublished(pending.Message, pending.RetryAtUtc), true);
        }

        if (!allowUsdFallback) return (new InvestmentPriceResult.NotFound(), true);

        // Historical or otherwise unknown rates retain the existing USD fallback. A current-day
        // publication miss is handled above so the caller gets an explicit retry message instead.
        logger.LogWarning("No exchange rate {From}→{To} on {Date}; falling back to USD", sourceCurrency.ShortName, targetCurrency.ShortName, date.Date);

        if (string.Equals(sourceCurrencyName, DefaultCurrency.USD.ShortName, StringComparison.OrdinalIgnoreCase))
            return (new InvestmentPriceResult.Success(price), false);

        var usdRateResult = await currencyExchangeService.GetExchangeRateResultAsync(sourceCurrency, DefaultCurrency.USD, date.Date, ct);
        if (usdRateResult is CurrencyExchangeRateResult.NotYetPublished usdPending)
        {
            logger.LogInformation("{Message}", usdPending.Message);
            return (new InvestmentPriceResult.NotYetPublished(usdPending.Message, usdPending.RetryAtUtc), false);
        }

        return usdRateResult is CurrencyExchangeRateResult.Success(var usdRate)
            ? (Priced(price * usdRate), false)
            : (new InvestmentPriceResult.NotFound(), false);
    }

    private static InvestmentPriceResult Priced(decimal price) =>
        price > 0 ? new InvestmentPriceResult.Success(price) : new InvestmentPriceResult.NotFound();
}