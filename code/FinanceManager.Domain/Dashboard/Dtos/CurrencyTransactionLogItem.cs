using FinanceManager.Domain.Transactions.Cash.Dtos;

namespace FinanceManager.Domain.Dashboard.Dtos;

/// <param name="BalanceAfter">The pooled balance of the entry's currency after it, computed on read; null when omitted or the entry changed during loading.</param>
public record CurrencyTransactionLogItem(CashLogEntry Entry, decimal? BalanceAfter = null) : TransactionLogItem;