namespace FinanceManager.Contracts.Dashboard;

/// <summary>One currency's cash balance at the selected end and its movement since the range opened.</summary>
public sealed record CashBalanceSummaryDto(string Currency, decimal Balance, decimal Change, decimal? ChangePercent);