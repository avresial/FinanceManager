using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using System.Collections.Concurrent;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>
/// The exchange-rate series one request has loaded, shared by every money-flow leg (cash, bonds). A cold rate store resolves
/// only part of a long range per call, so loading a series once per leg could give the legs different rates for the same
/// date; one shared load keeps a purchase funded from cash in the same currency netting to zero. Registered per request.
/// </summary>
public sealed class MoneyFlowRateCache(ICurrencyExchangeService exchangeService)
{
    private readonly ConcurrentDictionary<(string From, string To, DateTime Start, DateTime End), Lazy<Task<Dictionary<DateTime, decimal>>>> _series = [];

    /// <summary>The <see cref="CurrencyRateSeries"/> for the pair and range, loaded on first use.</summary>
    public Task<Dictionary<DateTime, decimal>> GetAsync(Currency from, Currency to, DateTime start, DateTime end) =>
        _series.GetOrAdd(
            (from.ShortName.Trim().ToUpperInvariant(), to.ShortName.Trim().ToUpperInvariant(), start.Date, end.Date),
            _ => new Lazy<Task<Dictionary<DateTime, decimal>>>(() => CurrencyRateSeries.LoadAsync(exchangeService, from, to, start, end))).Value;
}