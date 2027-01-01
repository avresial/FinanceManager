using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <summary>
/// Converts flows at posting-date rates and held balances at valuation-date rates in the same request.
/// </summary>
internal static class MoneyFlowConversion
{
    /// <summary>
    /// Sums the converted amounts per calendar day. Rates come from <see cref="CurrencyRateSeries"/> through the request's
    /// <see cref="MoneyFlowRateCache"/>, so every leg uses the same series; it carries the last known rate across non-publishing days. A minor quote unit (GBX) converts through its major currency, as source or target.
    /// A flow with no rate for its day is left out and logged. When <paramref name="skippedCurrencies"/> is supplied, the
    /// currency of every skipped flow is added to it, so callers can flag currencies whose rates are missing. <paramref name="skippedFlows"/>
    /// receives the flows themselves, for callers that need to know the day too.
    /// </summary>
    public static async Task<Dictionary<DateTime, decimal>> SumByDayAsync(
        IReadOnlyCollection<MoneyFlowAmount> flows,
        Currency target,
        DateTime start,
        DateTime end,
        MoneyFlowRateCache rateCache,
        ILogger logger,
        ISet<string>? skippedCurrencies = null,
        CancellationToken cancellationToken = default, bool fillBeforeFirstRate = true, ICollection<MoneyFlowAmount>? skippedFlows = null)
    {
        Dictionary<DateTime, decimal> result = [];
        if (flows.Count == 0) return result;

        var (targetMajor, targetMultiplier) = ToMajor(target);
        // One rate series per major currency: GBX and GBP flows share the GBP series.
        foreach (var group in flows.GroupBy(flow => ToMajor(flow.Currency).Major.ShortName.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = ToMajor(group.First().Currency).Major;
            var rates = await rateCache.GetAsync(source, targetMajor, start, end, cancellationToken, fillBeforeFirstRate);

            var skipped = 0;
            foreach (var flow in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!CurrencyRateSeries.TryGet(rates, flow.Date, out var rate))
                {
                    skipped++;
                    skippedCurrencies?.Add(flow.Currency.ShortName.Trim().ToUpperInvariant());
                    skippedFlows?.Add(flow);
                    continue;
                }

                var day = flow.Date.Date;
                result[day] = result.GetValueOrDefault(day) + flow.Amount * rate * ToMajor(flow.Currency).Multiplier / targetMultiplier;
            }

            if (skipped > 0)
                logger.LogWarning(
                    "Money flow left out {Count} {Currency} amount(s) between {Start:yyyy-MM-dd} and {End:yyyy-MM-dd}: no exchange rate to {Target}.",
                    skipped, source.ShortName, start, end, targetMajor.ShortName);
        }

        return result;
    }

    // A minor quote unit is a hundredth of its major currency, which is the one that has published rates.
    internal static (Currency Major, decimal Multiplier) ToMajor(Currency currency) =>
        DefaultCurrency.MinorQuoteUnits.TryGetValue(currency.ShortName.Trim(), out var major)
            ? (new Currency(0, major, major), 0.01m)
            : (currency, 1m);
}