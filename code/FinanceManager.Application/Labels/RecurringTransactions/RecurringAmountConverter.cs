using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Converts detected recurring payments into one currency. A recorded charge uses the rate of its day; what is still
/// expected, and the monthly and yearly cost, use the latest known rate. Both carry the last known rate across days without one.
/// </summary>
internal static class RecurringAmountConverter
{
    // A first charge on a weekend or a holiday needs the last rate published before it.
    private const int _rateLookBackDays = 7;

    /// <summary>Converts in place, loading rates once per currency. A payment whose currency has no rate is left as it is.</summary>
    public static async Task ConvertAsync(
        IReadOnlyCollection<RecurringTransactionResult> results,
        Currency target,
        DateTime asOf,
        ICurrencyExchangeService exchangeService,
        CancellationToken cancellationToken)
    {
        var (targetMajor, targetMultiplier) = MoneyFlowConversion.ToMajor(target);
        var foreign = results
            .Where(x => x.Charges.Count > 0 && !string.IsNullOrEmpty(x.Currency))
            .Where(x => !string.Equals(x.Currency, CodeOf(target.ShortName), StringComparison.Ordinal))
            .Select(x => (Result: x, Source: MoneyFlowConversion.ToMajor(new Currency(0, x.Currency, x.Currency))))
            .GroupBy(x => CodeOf(x.Source.Major.ShortName));

        foreach (var group in foreign)
        {
            var start = group.Min(x => x.Result.Charges.Min(charge => charge.Date)).AddDays(-_rateLookBackDays);
            var rates = await CurrencyRateSeries.LoadAsync(
                exchangeService, group.First().Source.Major, targetMajor, start, asOf, cancellationToken, fillBeforeFirstRate: false);

            foreach (var (result, source) in group)
                Convert(result, CodeOf(target.ShortName), rates, asOf, source.Multiplier / targetMultiplier);
        }
    }

    private static string CodeOf(string currency) => currency.Trim().ToUpperInvariant();

    private static void Convert(
        RecurringTransactionResult result,
        string target,
        IReadOnlyDictionary<DateTime, decimal> rates,
        DateTime asOf,
        decimal unitFactor)
    {
        if (!CurrencyRateSeries.TryGet(rates, asOf, out var latestRate)) return;

        decimal AtLatestRate(decimal amount) => Math.Round(amount * latestRate * unitFactor, 2);

        var original = new RecurringOriginalAmounts(result.Currency, result.LastAmount, result.PreviousAmount);
        result.Original = original;
        result.Currency = target;
        result.LastAmount = AtLatestRate(original.LastAmount);
        // Both at one rate and the difference converted as a whole, so only a changed price shows up as one.
        result.PreviousAmount = result.LastAmount - AtLatestRate(original.PriceDelta);
        result.MonthlyCost = AtLatestRate(result.MonthlyCost);
        result.Value = result.MonthlyCost;
        result.AnnualCost = result.MonthlyCost * 12m;
        result.Charges = result.Charges
            .Select(charge => CurrencyRateSeries.TryGet(rates, charge.Date, out var rate)
                ? new RecurringCharge(charge.Date, Math.Round(charge.Amount * rate * unitFactor, 2), target, charge.Amount)
                : charge)
            .ToList();
    }
}
