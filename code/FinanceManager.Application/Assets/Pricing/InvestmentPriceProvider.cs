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
        CancellationToken ct, bool allowUsdFallback)
    {
        if (assetListingId <= 0) return new InvestmentPriceResult.NotFound();

        // Cache-first: a hit must not depend on any repository I/O.
        var cacheKey = CacheKey(assetListingId, targetCurrency, asOf);
        if (cache.TryGetValue(cacheKey, out decimal cached)) return new InvestmentPriceResult.Success(cached);

        var listing = await listingRepository.Get(assetListingId, ct);
        if (listing is null) return new InvestmentPriceResult.NotFound();

        // Exchanges are closed at the weekend, so a Saturday/Sunday "as of" is priced from that
        // week's Friday close rather than from dates no provider will ever publish.
        var priceDate = MarketCalendar.LastMarketDay(asOf);

        var quote = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayEnd(priceDate), cancellationToken: ct);
        if (quote is null)
        {
            await quoteIngestion.FetchAndStoreAsync(listing, priceDate.AddDays(-FetchLookbackDays), priceDate, ct);
            quote = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayEnd(priceDate), cancellationToken: ct);
        }

        if (quote is null) return new InvestmentPriceResult.NotFound();

        return await ConvertAndCacheAsync(quote, targetCurrency, asOf, cacheKey, ct, allowUsdFallback);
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
            var best = quotes[listingId].SkipWhile(quote => quote.PriceTime > DayEnd(priceDate)).Take(2).ToList();
            // Two sources tie for the day: only the single-price query says which one counts, so leave it to that.
            if (best is [var first, var second] && first.PriceTime == second.PriceTime && first.IsManual() == second.IsManual())
                continue;

            var quote = best.FirstOrDefault();
            // Nothing in the loaded range means the latest quote is older than it, the same one for every such day.
            if (quote is null && !olderQuotes.TryGetValue(listingId, out quote))
                olderQuotes[listingId] = quote = await priceQuoteRepository.GetLatestOnOrBefore(listingId, start.AddTicks(-1), cancellationToken: ct);

            if (quote is null) continue;

            // A USD fallback is not a price in the target currency; the single-price path reports it.
            if (await ConvertAndCacheAsync(quote, targetCurrency, asOf, cacheKey, ct, allowUsdFallback: false, currencies)
                is InvestmentPriceResult.Success(var price))
                prices[(listingId, asOf)] = price;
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
        Dictionary<string, Currency>? currencies = null)
    {
        var (result, direct) = await ConvertAsync(quote.Price, quote.Currency, targetCurrency, asOf, ct, allowUsdFallback, currencies);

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
        if (IsPriceMissing(listing, existing, startDate, endDate))
        {
            await quoteIngestion.FetchAndStoreAsync(listing, startDate, endDate, ct);
            existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        }

        var bestByDate = existing.BestPerDay();

        var latestKnown = await priceQuoteRepository.GetLatestOnOrBefore(assetListingId, DayStart(startDate), cancellationToken: ct);

        var series = new Dictionary<DateTime, PriceQuote>();
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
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

        foreach (var name in sourceCurrencyNames)
        {
            var fromCurrency = await currencyRepository.GetOrAdd(name, name, ct);
            var rates = await currencyExchangeService.GetExchangeRateAsync(fromCurrency, targetCurrency, startDate, endDate);
            var rateMap = new Dictionary<DateTime, decimal>(rates.Count);
            foreach (var (rateDate, value) in rates)
            {
                if (value is not null)
                    rateMap[rateDate.Date] = value.Value;
            }

            FillRateGaps(rateMap, startDate, endDate);

            // A currency with no rate anywhere in the range gets one whole-range fallback
            // conversion (which may cross through USD), never one lookup per day.
            if (rateMap.Count == 0)
            {
                var (unitResult, _) = await ConvertAsync(1m, name, targetCurrency, endDate, ct);
                if (unitResult is InvestmentPriceResult.Success(var unitRate))
                {
                    for (var date = startDate; date <= endDate; date = date.AddDays(1))
                        rateMap[date] = unitRate;
                }
            }

            ratesByCurrency[name] = rateMap;
        }

        var series = new Dictionary<DateTime, decimal>((endDate - startDate).Days + 1);
        foreach (var (date, latestKnown) in quotes)
        {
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

        // The closing value must use the same quote, cache scope and exact FX resolution as
        // point valuation. A range may have carried FX after its provider budget was exhausted.
        series[endDate] = await GetPricePerUnitAsync(assetListingId, targetCurrency, end, ct);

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
        if (!IsPriceMissing(listing, existing, startDate, endDate))
            return existing.Count > 0;

        await quoteIngestion.FetchAndStoreAsync(listing, startDate, endDate, ct);

        existing = await priceQuoteRepository.GetRange(assetListingId, DayStart(startDate), DayEnd(endDate), ct);
        return existing.Count > 0;
    }

    private static bool IsPriceMissing(AssetListing listing, IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end) =>
        NeedsFetch(existing, start, end) || PriceGaps.SourcesToAsk(existing, listing.MarketDataSymbols).Count > 0;

    // FX gaps (weekends, holidays, dates past the exchange service's per-call resolution cap)
    // reuse the nearest known rate in the range: forward-fill first, then backfill the leading
    // edge from the earliest known rate.
    private static void FillRateGaps(Dictionary<DateTime, decimal> rateMap, DateTime startDate, DateTime endDate)
    {
        if (rateMap.Count == 0) return;

        var todayUtc = DateTime.UtcNow.Date;
        decimal? carried = null;
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            if (rateMap.TryGetValue(date, out var known))
                carried = known;
            else if (date.Date != todayUtc && carried is decimal rate)
                rateMap[date] = rate;
        }

        var earliest = rateMap[rateMap.Keys.Min()];
        for (var date = startDate; date <= endDate && !rateMap.ContainsKey(date); date = date.AddDays(1))
            rateMap[date] = earliest;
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

        var rateResult = await currencyExchangeService.GetExchangeRateResultAsync(sourceCurrency, targetCurrency, date.Date);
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

        var usdRateResult = await currencyExchangeService.GetExchangeRateResultAsync(sourceCurrency, DefaultCurrency.USD, date.Date);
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