namespace FinanceManager.Contracts.Dashboard;

/// <summary>The cash balance hero's summaries and, when there is one visible currency, its closing balance series.</summary>
public sealed record TransactionCashBalanceDto(List<CashBalanceSummaryDto> Balances, List<CashBalancePointDto> Series);