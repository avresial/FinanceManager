using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Remembers the past days for which every provider answered that there is no rate, so weekends and holidays are not requested again
/// for every chart. Failed reads, today and rates that are not published yet are always asked again. It sits below the stored rates,
/// so a rate that is added to the database later is still found.
/// </summary>
internal sealed class ConfirmedMissCurrencyExchangeRateSource(ICurrencyExchangeRateSource inner, IMemoryCache cache) : ICurrencyExchangeRateSource
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(24);
    private static readonly CurrencyExchangeRateResolution _noRate =
        new(new CurrencyExchangeRateResult.NotFound(), CurrencyExchangeRateSource.Unavailable);

    public async Task<IReadOnlyDictionary<DateTime, CurrencyExchangeRateResolution>> ResolveAsync(
        Currency fromCurrency,
        Currency toCurrency,
        IReadOnlyCollection<DateTime> dates,
        bool reuseCachedMisses,
        CancellationToken ct = default,
        CurrencyExchangeRateResolutionContext? context = null)
    {
        // Read before asking: an answer given just before midnight is not yet one about a past day.
        var today = DateTime.UtcNow.Date;
        Dictionary<DateTime, CurrencyExchangeRateResolution> results = [];
        List<DateTime> unknown = [];
        foreach (var date in dates)
        {
            if (cache.TryGetValue(Key(date), out _)) results[date] = _noRate;
            else unknown.Add(date);
        }
        if (unknown.Count == 0) return results;

        foreach (var (date, resolution) in await inner.ResolveAsync(fromCurrency, toCurrency, unknown, reuseCachedMisses, ct, context))
        {
            results[date] = resolution;
            if (resolution.Result is CurrencyExchangeRateResult.NotFound && date.Date < today)
                cache.Set(Key(date), true, _lifetime);
        }
        return results;

        string Key(DateTime date) => $"EXCHANGE_RATE_NONE_{Code(fromCurrency)}_{Code(toCurrency)}_{date:yyyyMMdd}";
        static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
    }
}