using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Remembers the past days for which every provider answered that there is no rate, so weekends and holidays are not requested again
/// for every chart. Only point lookups reuse today’s miss for 15 minutes. It sits below the stored rates,
/// so a rate that is added to the database later is still found.
/// </summary>
internal sealed class ConfirmedMissCurrencyExchangeRateSource(
    ICurrencyExchangeRateSource inner,
    IMemoryCache cache,
    IExchangeRateRepository repository,
    ExchangeRateProviderSettings settings) : ICurrencyExchangeRateSource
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
            if ((date < today || reuseCachedMisses) && cache.TryGetValue(Key(date), out _)) results[date] = _noRate;
            else unknown.Add(date);
        }
        if (unknown.Count == 0) return results;

        // Leave a week for late publications. The stored-rate source has already checked both directions.
        var cutoff = today.AddDays(-7);
        var persist = repository.SupportsPersistentMisses && unknown.Min() < cutoff;
        if (persist)
        {
            var stored = await repository.GetConfirmedMisses(fromCurrency.ShortName, toCurrency.ShortName, unknown.Min(), unknown.Max(), settings.Fingerprint, ct);
            foreach (var date in unknown)
            {
                if (!stored.Contains(date)) continue;
                results[date] = _noRate;
                cache.Set(Key(date), true, _lifetime);
            }
            unknown.RemoveAll(stored.Contains);
            if (unknown.Count == 0) return results;
        }

        List<DateTime> confirmed = [];
        foreach (var (date, resolution) in await inner.ResolveAsync(fromCurrency, toCurrency, unknown, reuseCachedMisses, ct, context))
        {
            results[date] = resolution;
            if (resolution.Result is CurrencyExchangeRateResult.NotFound && (date < today || reuseCachedMisses)
                && settings.CanConfirm(fromCurrency, toCurrency, date))
            {
                cache.Set(Key(date), true, date < today ? _lifetime : TimeSpan.FromMinutes(15));
                if (persist && date < cutoff) confirmed.Add(date);
            }
        }
        if (confirmed.Count > 0)
            await repository.AddConfirmedMisses(fromCurrency.ShortName, toCurrency.ShortName, confirmed, settings.Fingerprint, ct);
        return results;

        string Key(DateTime date) => $"EXCHANGE_RATE_NONE_{(date < today ? "past" : "point")}_{settings.Fingerprint}_{Code(fromCurrency)}_{Code(toCurrency)}_{date:yyyyMMdd}";
        static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
    }
}