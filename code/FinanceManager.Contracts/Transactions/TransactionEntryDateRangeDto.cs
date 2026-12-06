namespace FinanceManager.Contracts.Transactions;

/// <summary>The UTC posting dates of the caller's oldest and newest entry of one currency or bond definition.</summary>
public record TransactionEntryDateRangeDto(DateTime FirstPostingDate, DateTime LastPostingDate);