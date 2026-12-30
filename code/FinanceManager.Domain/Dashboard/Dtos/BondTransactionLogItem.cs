using FinanceManager.Domain.Transactions.Bonds.Dtos;

namespace FinanceManager.Domain.Dashboard.Dtos;

/// <param name="PositionAfter">The pooled units of the entry's bond definition after it, computed on read; null when omitted or the entry changed during loading.</param>
public record BondTransactionLogItem(BondLogEntry Entry, decimal? PositionAfter = null) : TransactionLogItem;