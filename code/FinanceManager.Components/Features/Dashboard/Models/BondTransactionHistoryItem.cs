using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <param name="PositionAfter">The pooled units of the entry's bond after it, from the feed; null when it was not sent.</param>
public record BondTransactionHistoryItem(BondEntry Entry, string? BondName = null, decimal? PositionAfter = null)
    : TransactionHistoryItem
{
    public override TransactionKind Kind => TransactionKind.Bond;
    public override long EntryId => Entry.EntryId;
    public override DateTime Date => Entry.PostingDate;
}