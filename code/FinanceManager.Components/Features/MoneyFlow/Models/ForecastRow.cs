namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>
/// One recurring pattern with all its payments in the forecast. <paramref name="Day"/> is the day of the month of the first one;
/// it is null for weekly payments and when the row above has the same day.
/// </summary>
public sealed record ForecastRow(Guid PatternId, int? Day, string Name, string? Note, decimal Amount, IReadOnlyList<ForecastPayment> Payments)
{
    public bool IsIncome => Amount > 0m;
}