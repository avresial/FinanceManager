using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Remembers for a few minutes which providers failed or stayed silent, so later lookups do not wait for them again. It holds no
/// rates and is read below the stored ones, so it can neither hide a rate stored later nor confirm that a rate is missing.
/// A lookup with a time limit gives up sooner and on less evidence, so what it notes is for other limited lookups only, while
/// an outage seen by a lookup without a limit holds for both.
/// </summary>
internal sealed class RecentProviderFailures(IMemoryCache cache)
{
    /// <summary>How long a failure is remembered.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);

    /// <summary>Whether a lookup with a time limit should leave the provider out.</summary>
    public bool Contains(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.TryGetValue(Key(provider), out _) || cache.TryGetValue(Key(provider, from, to), out _) || IsOut(provider, from, to);

    /// <summary>Whether a lookup without a time limit should leave the provider out.</summary>
    public bool IsOut(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.TryGetValue(OutageKey(Key(provider)), out _) || cache.TryGetValue(OutageKey(Key(provider, from, to)), out _);

    /// <summary>A provider that did not answer in time will not do so for another pair either.</summary>
    public void AddTimeout(ICurrencyExchangeRateProvider provider) => cache.Set(Key(provider), true, Lifetime);

    public void AddFailure(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.Set(Key(provider, from, to), true, Lifetime);

    /// <summary>The provider gave no answer at all for as long as a lookup without a limit waits.</summary>
    public void AddOutage(ICurrencyExchangeRateProvider provider) => cache.Set(OutageKey(Key(provider)), true, Lifetime);

    /// <summary>The provider failed several days asked for the pair and answered none.</summary>
    public void AddOutage(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.Set(OutageKey(Key(provider, from, to)), true, Lifetime);

    private static string OutageKey(string key) => $"{key}_OUT";

    private static string Key(ICurrencyExchangeRateProvider provider) => $"EXCHANGE_RATE_PROVIDER_FAILED_{provider.GetType().FullName}";

    private static string Key(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        $"{Key(provider)}_{Code(from)}_{Code(to)}";

    private static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
}