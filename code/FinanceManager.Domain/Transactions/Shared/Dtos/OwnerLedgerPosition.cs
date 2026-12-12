namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// The pooled balance of one partition of an owner's ledger: the sum of <c>ValueChange</c> up to a point in time,
/// the posting date of the latest entry included in it, and the posting date of the latest entry that added to it (null when none did).
/// The partition is the currency for cash and the bond definition for bonds, where the latest addition is the purchase interest accrues from.
/// </summary>
public sealed record OwnerLedgerPosition(int PartitionId, decimal Value, DateTime LastPostingDate, DateTime? LastIncreaseDate);