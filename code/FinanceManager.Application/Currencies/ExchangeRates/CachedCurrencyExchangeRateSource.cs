using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>Resolves exact daily rates from memory before delegating unresolved dates.</summary>
internal sealed class CachedCurrencyExchangeRateSource(
    ICurrencyExchangeRateSource inner,
    IMemoryCache cache,
    ExchangeRateProviderSettings? settings = null) : ICurrencyExchangeRateSource
{
    private static readonly MemoryCacheEntryOptions _cacheOptions = new()
    {
        SlidingExpiration = TimeSpan.FromHours(1)
    };

    private static readonly MemoryCacheEntryOptions _missCacheOptions = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15)
    };

    // A failed read may come from a provider that was only skipped, so it is kept just long enough not to repeat the database
    // reads for the same day many times, and recovery is not held back once the provider is asked again.
    private static readonly MemoryCacheEntryOptions _failureCacheOptions = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30)
    };

    public async Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> ResolveAsync(
        Currency fromCurrency,
        Currency toCurrency,
        IReadOnlyCollection<DateTime> dates,
        bool reuseCachedMisses,
        CancellationToken ct = default,
        CurrencyExchangeRateResolutionContext? context = null)
    {
        context ??= new CurrencyExchangeRateResolutionContext();
        var orderedDates = dates
            .Select(NormalizeDate)
            .Distinct()
            .OrderBy(date => date)
            .ToList();
        if (orderedDates.Count == 0)
            return new Dictionary<DateTime, CurrencyExchangeRateResolution>();

        Dictionary<DateTime, CurrencyExchangeRateResolution> results = [];
        List<DateTime> missingDates = [];
        foreach (var date in orderedDates)
        {
            var key = GetCacheKey(fromCurrency, toCurrency, date);
            if (cache.TryGetValue(key, out CurrencyExchangeRateResolution? cached)
                && cached?.Result is CurrencyExchangeRateResult.Success && IsExact(cached.Source))
            {
                results[date] = cached;
            }
            else if (reuseCachedMisses && cache.TryGetValue((key, settings?.Fingerprint), out CurrencyExchangeRateResolution? pending)
                && pending is not null)
            {
                results[date] = pending;
            }
            else
            {
                missingDates.Add(date);
            }
        }

        if (missingDates.Count == 0)
            return results;

        var delegated = await inner.ResolveAsync(fromCurrency, toCurrency, missingDates, reuseCachedMisses, ct, context);
        foreach (var (date, resolution) in delegated)
        {
            results[date] = resolution;
            if (resolution.Result is CurrencyExchangeRateResult.Success && IsExact(resolution.Source))
            {
                cache.Set(GetCacheKey(fromCurrency, toCurrency, date), resolution, _cacheOptions);
            }
            // NotFound answers belong below the database so a later stored rate wins immediately.
            else if (reuseCachedMisses && resolution.Result is CurrencyExchangeRateResult.Failed or CurrencyExchangeRateResult.NotYetPublished)
            {
                cache.Set((GetCacheKey(fromCurrency, toCurrency, date), settings?.Fingerprint), resolution,
                    resolution.Result is CurrencyExchangeRateResult.Failed ? _failureCacheOptions : _missCacheOptions);
            }
        }

        return results;
    }

    private static string GetCacheKey(Currency fromCurrency, Currency toCurrency, DateTime date) =>
        $"EXCHANGE_RATE_RESULT_{NormalizeCurrency(fromCurrency.ShortName)}_{NormalizeCurrency(toCurrency.ShortName)}_{date:yyyyMMdd}";

    private static bool IsExact(CurrencyExchangeRateSource source) =>
        source is CurrencyExchangeRateSource.Stored
            or CurrencyExchangeRateSource.Provider
            or CurrencyExchangeRateSource.SameCurrency;

    private static string NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? string.Empty : currency.Trim().ToUpperInvariant();

    private static DateTime NormalizeDate(DateTime date) =>
        DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
}