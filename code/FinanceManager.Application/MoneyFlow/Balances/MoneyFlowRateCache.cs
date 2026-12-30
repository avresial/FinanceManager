using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using System.Collections.Concurrent;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>
/// Shares a single exchange-rate series per pair and range across the request's cash and bond flows.
/// Both legs of a cash-funded purchase use the same rates even if a provider publishes an update during the request.
/// </summary>
public sealed class MoneyFlowRateCache(ICurrencyExchangeService exchangeService)
{
    private readonly ConcurrentDictionary<(string From, string To, DateTime Start, DateTime End, bool FillBeforeFirstRate), Lazy<Task<Dictionary<DateTime, decimal>>>> _series = [];

    /// <summary>The <see cref="CurrencyRateSeries"/> for the pair and range, loaded on first use.</summary>
    public Task<Dictionary<DateTime, decimal>> GetAsync(Currency from, Currency to, DateTime start, DateTime end, CancellationToken cancellationToken = default, bool fillBeforeFirstRate = true) =>
        _series.GetOrAdd(
            (from.ShortName.Trim().ToUpperInvariant(), to.ShortName.Trim().ToUpperInvariant(), start.Date, end.Date, fillBeforeFirstRate),
            _ => new Lazy<Task<Dictionary<DateTime, decimal>>>(() => CurrencyRateSeries.LoadAsync(exchangeService, from, to, start, end, cancellationToken, fillBeforeFirstRate))).Value;
}