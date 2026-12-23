namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>
/// One day with its balance at the end of the day. <paramref name="Offset"/> counts from the first day of the forecast: that day
/// is 0, history is negative.
/// </summary>
public sealed record ForecastDay(int Offset, DateOnly Date, decimal Balance, IReadOnlyList<ForecastPayment> Payments);