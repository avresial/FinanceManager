namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>Days in a row, both ends included.</summary>
public sealed record ForecastPeriod(ForecastDay First, ForecastDay Last);