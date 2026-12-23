using FinanceManager.Domain.Currencies.Services;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Carries request-scoped provider state across direct and USD-cross lookups without sharing state
/// between unrelated requests.
/// </summary>
public sealed class CurrencyExchangeRateResolutionContext(ExchangeRateLookupLimit? limit = null)
{
    private readonly Dictionary<DateTime, HashSet<ICurrencyExchangeRateProvider>> _outOfRangeProviders = [];

    /// <summary>The time providers may still take, or null when only their own timeouts apply.</summary>
    public ExchangeRateLookupLimit? Limit { get; } = limit;

    public HashSet<ICurrencyExchangeRateProvider> GetOutOfRangeProviders(DateTime date)
    {
        var normalizedDate = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
        return _outOfRangeProviders.TryGetValue(normalizedDate, out var providers)
            ? providers
            : _outOfRangeProviders[normalizedDate] = [];
    }
}