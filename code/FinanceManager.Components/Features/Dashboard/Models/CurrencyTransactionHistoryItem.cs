using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <param name="BalanceAfter">The pooled balance of <paramref name="Currency"/> after this entry, from the feed; null when it was not sent.</param>
public record CurrencyTransactionHistoryItem(string Currency, CashEntry Entry, decimal? BalanceAfter = null)
    : TransactionHistoryItem
{
    public override TransactionKind Kind => TransactionKind.Cash;
    public override long EntryId => Entry.EntryId;
    public override DateTime Date => Entry.PostingDate;
}