using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Remembers the past days for which every provider answered that there is no rate, so weekends and holidays are not requested again
/// for every chart. Failed reads, today and rates that are not published yet are always asked again. It sits below the stored rates,
/// so a rate that is added to the database later is still found. A miss is not stored while a provider that could answer is switched off.
/// </summary>
internal sealed class ConfirmedMissCurrencyExchangeRateSource(
    ICurrencyExchangeRateSource inner,
    IMemoryCache cache,
    IExchangeRateRepository repository,
    IEnumerable<ICurrencyExchangeRateProvider> providers) : ICurrencyExchangeRateSource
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

        // Leave a week for late publications. The stored-rate source has already checked both directions.
        var cutoff = today.AddDays(-7);
        var persist = repository.SupportsPersistentMisses && unknown.Min() < cutoff;
        if (persist)
        {
            var stored = await repository.GetConfirmedMisses(fromCurrency.ShortName, toCurrency.ShortName, unknown.Min(), unknown.Max(), ct);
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
            if (resolution.Result is CurrencyExchangeRateResult.NotFound && date.Date < today)
            {
                cache.Set(Key(date), true, _lifetime);
                // Memory needs no such check: providers are switched only at startup, which empties it.
                if (persist && date < cutoff && !providers.Any(x => x.IsSwitchedOffFor(fromCurrency, toCurrency) && !x.NeverPublishesOn(date)))
                    confirmed.Add(date);
            }
        }
        if (confirmed.Count > 0)
            await repository.AddConfirmedMisses(fromCurrency.ShortName, toCurrency.ShortName, confirmed, ct);
        return results;

        string Key(DateTime date) => $"EXCHANGE_RATE_NONE_{Code(fromCurrency)}_{Code(toCurrency)}_{date:yyyyMMdd}";
        static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
    }
}