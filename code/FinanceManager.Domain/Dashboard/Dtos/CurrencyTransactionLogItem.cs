using FinanceManager.Domain.Transactions.Cash.Dtos;

namespace FinanceManager.Domain.Dashboard.Dtos;

/// <param name="BalanceAfter">The pooled balance of the entry's currency after it, computed on read; null when it was not requested.</param>
public record CurrencyTransactionLogItem(CashLogEntry Entry, decimal? BalanceAfter = null) : TransactionLogItem;