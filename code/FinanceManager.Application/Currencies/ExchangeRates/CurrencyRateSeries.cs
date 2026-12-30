using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;

namespace FinanceManager.Application.Currencies.ExchangeRates;

/// <summary>
/// Loads a historical FX range once and carries known rates across non-publishing days. Chart
/// calculations use this instead of resolving a rate for every transaction or day.
/// </summary>
internal static class CurrencyRateSeries
{
    /// <param name="fillBeforeFirstRate">False leaves the days before the first known rate without one, instead of giving them that later rate.</param>
    /// <param name="limit">The time providers may take, or null to leave them their own timeouts.</param>
    public static async Task<Dictionary<DateTime, decimal>> LoadAsync(
        ICurrencyExchangeService exchangeService,
        Currency fromCurrency,
        Currency toCurrency,
        DateTime start,
        DateTime end,
        CancellationToken cancellationToken = default,
        bool fillBeforeFirstRate = true,
        ExchangeRateLookupLimit? limit = null)
    {
        var startDate = start.Date;
        var endDate = end.Date;
        if (startDate > endDate) return [];

        if (string.Equals(fromCurrency.ShortName, toCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
        {
            var sameCurrency = new Dictionary<DateTime, decimal>();
            for (var date = startDate; date <= endDate; date = date.AddDays(1))
                sameCurrency[date] = 1m;

            return sameCurrency;
        }

        var rates = limit is not null
            ? await exchangeService.GetExchangeRateAsync(fromCurrency, toCurrency, startDate, endDate, limit, cancellationToken)
            : cancellationToken == default
            ? await exchangeService.GetExchangeRateAsync(fromCurrency, toCurrency, startDate, endDate)
            : await exchangeService.GetExchangeRateAsync(fromCurrency, toCurrency, startDate, endDate, cancellationToken);
        return FillGaps(rates, startDate, endDate, fillBeforeFirstRate);
    }

    public static Dictionary<DateTime, decimal> FillGaps(
        IEnumerable<(DateTime Date, decimal? Value)> rates, DateTime startDate, DateTime endDate, bool fillBeforeFirstRate = true)
    {
        var knownRates = rates
            .Where(x => x.Value is > 0m)
            .ToDictionary(x => x.Date.Date, x => x.Value!.Value);
        if (knownRates.Count == 0) return knownRates;

        // FX providers do not publish on every calendar day. Use the last known rate for the
        // trailing gaps and the first known rate for a range that starts before publication.
        decimal? carried = null;
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            if (knownRates.TryGetValue(date, out var rate))
                carried = rate;
            else if (carried is decimal previousRate)
                knownRates[date] = previousRate;
        }

        if (!fillBeforeFirstRate) return knownRates;

        var firstRate = knownRates.OrderBy(x => x.Key).First().Value;
        for (var date = startDate; date <= endDate && !knownRates.ContainsKey(date); date = date.AddDays(1))
            knownRates[date] = firstRate;

        return knownRates;
    }

    public static bool TryGet(
        IReadOnlyDictionary<DateTime, decimal> rates,
        DateTime date,
        out decimal rate) =>
        rates.TryGetValue(date.Date, out rate);
}