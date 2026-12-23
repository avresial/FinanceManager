using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Remembers for a few minutes which providers failed, so lookups with a time limit do not wait for them again. It holds no
/// rates and is read below the stored ones, so it can neither hide a rate stored later nor confirm that a rate is missing.
/// </summary>
internal sealed class RecentProviderFailures(IMemoryCache cache)
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(3);

    public bool Contains(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.TryGetValue(Key(provider), out _) || cache.TryGetValue(Key(provider, from, to), out _);

    /// <summary>A provider that did not answer in time will not do so for another pair either.</summary>
    public void AddTimeout(ICurrencyExchangeRateProvider provider) => cache.Set(Key(provider), true, _lifetime);

    public void AddFailure(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        cache.Set(Key(provider, from, to), true, _lifetime);

    private static string Key(ICurrencyExchangeRateProvider provider) => $"EXCHANGE_RATE_PROVIDER_FAILED_{provider.GetType().FullName}";

    private static string Key(ICurrencyExchangeRateProvider provider, Currency from, Currency to) =>
        $"{Key(provider)}_{Code(from)}_{Code(to)}";

    private static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();
}