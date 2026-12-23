namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>The part of a calendar month that lies in the forecast. Its closing balance is the one of <paramref name="Last"/>.</summary>
public sealed record ForecastMonth(ForecastDay First, ForecastDay Last, IReadOnlyList<ForecastPayment> Payments)
{
    public int DayCount => Last.Offset - First.Offset + 1;
}