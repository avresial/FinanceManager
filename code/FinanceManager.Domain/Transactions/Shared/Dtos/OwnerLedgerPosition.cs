namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// The pooled balance of one partition of an owner's ledger: the sum of <c>ValueChange</c> up to a point in time,
/// the posting date of the latest entry included in it, and the posting date of the latest entry that added to it (null when none did).
/// Cash is partitioned by currency. Bond positions carry the purchases needed to price each remaining lot.
/// </summary>
public sealed record OwnerLedgerPosition(int PartitionId, decimal Value, DateTime LastPostingDate, DateTime? LastIncreaseDate)
{
    /// <summary>
    /// The purchases that built the balance, newest first; <see cref="LedgerPurchase.Previous"/> points to the next older purchase.
    /// Null when no purchase history is available, in which case the balance is treated as a single lot.
    /// </summary>
    public LedgerPurchase? Purchases { get; init; }

    /// <summary>
    /// FIFO sales leave the newest units. Walk back only far enough to cover the balance, including
    /// any partially sold lot. Single purchases and oversold positions keep their existing date fallback.
    /// </summary>
    public IEnumerable<(DateOnly Date, decimal Units)> RemainingLots()
    {
        if (Value == 0m) yield break;

        if (Purchases is null || Value < 0m)
        {
            yield return (DateOnly.FromDateTime(LastIncreaseDate ?? LastPostingDate), Value);
            yield break;
        }

        var remaining = Value;
        for (var purchase = Purchases; purchase is not null; purchase = purchase.Previous)
        {
            var units = Math.Min(remaining, purchase.Units);
            yield return (purchase.Date, units);
            remaining -= units;
            if (remaining == 0m) yield break;
        }

        throw new InvalidOperationException($"Purchases do not cover the balance of partition {PartitionId}.");
    }
}