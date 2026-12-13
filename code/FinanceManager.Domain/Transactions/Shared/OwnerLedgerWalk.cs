using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Transactions.Shared;

/// <summary>
/// The single running-balance walk over an <see cref="OwnerLedgerRange"/>. It answers "what was each partition's pooled
/// balance (and latest posting and increase dates) at this instant" for cash and bonds alike, so no service re-implements the opening +
/// delta arithmetic. Balances are computed once per partition as prefix sums, then read by binary search in any order.
/// </summary>
public sealed class OwnerLedgerWalk
{
    private readonly Dictionary<int, PartitionLedger> _partitions = [];

    public OwnerLedgerWalk(OwnerLedgerRange range) : this(range, trackPurchases: false) { }

    /// <summary>Keeps the dated lots needed to value a bond balance after each posting.</summary>
    public static OwnerLedgerWalk ForBonds(OwnerLedgerRange range) => new(range, trackPurchases: true);

    private OwnerLedgerWalk(OwnerLedgerRange range, bool trackPurchases)
    {
        foreach (var opening in range.Opening)
            _partitions[opening.PartitionId] = new PartitionLedger(opening, trackPurchases);

        foreach (var group in range.Points.GroupBy(p => p.PartitionId))
        {
            if (!_partitions.TryGetValue(group.Key, out var ledger))
                _partitions[group.Key] = ledger = new PartitionLedger(null, trackPurchases);
            ledger.Add(group.OrderBy(p => p.PostingDate).ThenBy(p => p.EntryId));
        }
    }

    /// <summary>The ids of every partition that has an opening balance or an entry in the range.</summary>
    public IReadOnlyCollection<int> PartitionIds => _partitions.Keys;

    /// <summary>True when the owner has no opening balance and no entry in the range, so every series is empty.</summary>
    public bool IsEmpty => _partitions.Count == 0;

    /// <summary>
    /// The pooled position of every partition that has at least one entry on or before <paramref name="instant"/>,
    /// ordered by partition id. Partitions that net to zero are kept; callers decide whether zero matters.
    /// </summary>
    public IReadOnlyList<OwnerLedgerPosition> At(DateTime instant)
    {
        // Posting dates are UTC and DateTime comparison ignores Kind, so a local instant is converted first.
        if (instant.Kind == DateTimeKind.Local) instant = instant.ToUniversalTime();
        List<OwnerLedgerPosition> positions = [];
        foreach (var (partitionId, ledger) in _partitions.OrderBy(p => p.Key))
            if (ledger.At(partitionId, instant) is OwnerLedgerPosition position)
                positions.Add(position);
        return positions;
    }

    /// <summary>
    /// The pooled position of one partition on or before <paramref name="instant"/>, or <c>null</c> when the partition has no opening
    /// balance and no entry by then.
    /// </summary>
    public OwnerLedgerPosition? PositionAt(int partitionId, DateTime instant) =>
        _partitions.TryGetValue(partitionId, out var ledger) ? ledger.At(partitionId, instant) : null;

    /// <summary>
    /// One entry per calendar day in [start.Date, end.Date], ascending, valued at the end of that day
    /// (entries posted on or before the day count).
    /// </summary>
    public IEnumerable<(DateTime Day, IReadOnlyList<OwnerLedgerPosition> Positions)> EachDayEnd(DateTime start, DateTime end)
    {
        for (var day = start.Date; day <= end.Date; day = day.AddDays(1))
            yield return (day, At(day.AddDays(1).AddTicks(-1)));
    }

    private sealed class PartitionLedger(OwnerLedgerPosition? opening, bool trackPurchases)
    {
        private readonly List<DateTime> _postingDates = [];
        private readonly List<decimal> _balances = [];
        private readonly List<DateTime?> _increaseDates = [];
        private readonly List<LedgerPurchase?>? _purchases = trackPurchases ? [] : null;

        public void Add(IEnumerable<OwnerLedgerPoint> orderedPoints)
        {
            var balance = opening?.Value ?? 0m;
            var lastIncreaseDate = opening?.LastIncreaseDate;
            var purchases = opening?.Purchases;
            foreach (var point in orderedPoints)
            {
                if (_purchases is not null && point.ValueChange > 0m && balance > 0m)
                {
                    // Share the earlier lots with preceding snapshots. A single lot needs only the last increase date.
                    purchases ??= new LedgerPurchase(DateOnly.FromDateTime(lastIncreaseDate ?? opening!.LastPostingDate), balance);
                    purchases = new LedgerPurchase(DateOnly.FromDateTime(point.PostingDate), point.ValueChange, purchases);
                }
                balance += point.ValueChange;
                if (point.ValueChange > 0m) lastIncreaseDate = point.PostingDate;
                if (balance <= purchases?.Units) purchases = null;
                _purchases?.Add(purchases);
                _postingDates.Add(point.PostingDate);
                _balances.Add(balance);
                _increaseDates.Add(lastIncreaseDate);
            }
        }

        public OwnerLedgerPosition? At(int partitionId, DateTime instant)
        {
            // Index of the last point posted on or before the instant.
            var low = 0;
            var high = _postingDates.Count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_postingDates[middle] <= instant) low = middle + 1;
                else high = middle;
            }

            if (low == 0) return opening;
            return new OwnerLedgerPosition(partitionId, _balances[low - 1], _postingDates[low - 1], _increaseDates[low - 1])
            {
                Purchases = _purchases?[low - 1],
            };
        }
    }
}