namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Salary and net investment purchases of twelve months, ending with the current one.</summary>
public sealed record InvestmentRateCardModel(DateOnly FirstMonth, decimal[] Salaries, decimal[] Invested, string[] SkippedCurrencies)
{
    public DateOnly CurrentMonth => FirstMonth.AddMonths(Salaries.Length - 1);

    public bool HasSalary => Salaries.Any(salary => salary > 0);

    /// <summary>
    /// Months without a salary are left out entirely: counting their purchases against the salary of other months
    /// would overstate the average.
    /// </summary>
    public decimal? Average
    {
        get
        {
            var paid = Enumerable.Range(0, Salaries.Length).Where(index => Salaries[index] > 0).ToList();
            return paid.Count == 0 ? null : paid.Sum(index => Invested[index]) / paid.Sum(index => Salaries[index]);
        }
    }

    /// <summary>What the whole year would bring at the pace of this year so far.</summary>
    public decimal YearEndProjection => Invested.TakeLast(CurrentMonth.Month).Sum() / CurrentMonth.Month * 12;

    /// <summary>Share of the month's salary that was invested, or null when no salary came in.</summary>
    public decimal? Rate(int index) => Salaries[index] > 0 ? Invested[index] / Salaries[index] : null;
}