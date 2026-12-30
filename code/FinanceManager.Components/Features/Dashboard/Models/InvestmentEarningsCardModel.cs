using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Everything the What you earned card shows for one range.</summary>
/// <param name="EndDate">Last day the figures cover, never later than the day they were calculated.</param>
/// <param name="Rows">Each investment and bond, best first.</param>
/// <param name="PeriodReturn">Time-weighted return over the range as a fraction, or null when it cannot be calculated.</param>
/// <param name="YearlyReturn">Money-weighted yearly return as a fraction, or null for a short range or when it cannot be calculated.</param>
/// <param name="MissingBondNames">Names omitted from the returns, absent in older snapshots.</param>
public sealed record InvestmentEarningsCardModel(
    PortfolioReturnAttributionStatus Status,
    int Days,
    DateTime EndDate,
    List<InvestmentEarningsRowModel> Rows,
    InvestmentEarningsRowModel Total,
    decimal? PeriodReturn,
    decimal? YearlyReturn,
    string? MissingBondNames = null)
{
    // A yearly rate stretched from a shorter range says little about a year.
    private const int _minimumDaysForYearlyReturn = 181;

    public static bool ShowsYearlyReturn(DateTime start, DateTime end) => CountDays(start, end) >= _minimumDaysForYearlyReturn;

    public static InvestmentEarningsCardModel FromResults(
        PortfolioReturnAttributionResult attribution, TimeWeightedReturnResult? periodReturn, MoneyWeightedReturnResult? yearlyReturn)
    {
        // Rounded before adding up, so the figures on the card always add up to the cent.
        List<InvestmentEarningsRowModel> rows =
        [
            .. attribution.Rows
                .Select(row => new InvestmentEarningsRowModel(
                    $"{(row.IsBond ? "bond" : "asset")}-{row.Id}", row.Name,
                    ToCents(row.MarketEffect), ToCents(row.FxEffect), ToCents(row.FeeEffect), ToCents(row.ExternalCashMovement)))
                .OrderByDescending(row => row.Earned)
                .ThenBy(row => row.Name, StringComparer.Ordinal)
                .ThenBy(row => row.Key, StringComparer.Ordinal),
        ];

        return new(
            attribution.Status,
            CountDays(attribution.StartDate, attribution.EndDate),
            attribution.EndDate,
            rows,
            new("all", "All investments", rows.Sum(row => row.PricesAndInterest), rows.Sum(row => row.ExchangeRates),
                rows.Sum(row => row.TradingFees), rows.Sum(row => row.PaidIn)),
            periodReturn?.TotalReturn,
            yearlyReturn?.AnnualizedReturn,
            attribution.MissingBonds.Count == 0 ? null : string.Join(", ", attribution.MissingBonds));
    }

    private static int CountDays(DateTime start, DateTime end) => (end.Date - start.Date).Days + 1;
    private static decimal ToCents(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}