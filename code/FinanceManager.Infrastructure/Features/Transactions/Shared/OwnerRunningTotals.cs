using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Transactions.Shared;

/// <summary>
/// The running total after given ledger entries: per partition (currency or bond definition), the sum of <c>ValueChange</c> over every
/// entry ordered at or before each one by posting date, then entry id. Shared by the cash and bond readers.
/// </summary>
internal static class OwnerRunningTotals
{
    /// <summary>One owner ledger row as the walk needs it; a member-init projection so the readers' queries stay composable.</summary>
    internal sealed class Row
    {
        public int PartitionId { get; init; }
        public long EntryId { get; init; }
        public DateTime PostingDate { get; init; }
        public decimal ValueChange { get; init; }
    }

    /// <summary>
    /// The total after each entry of <paramref name="ownerLedger"/> (already limited to one owner) whose id is in <paramref name="entryIds"/>;
    /// missing ids are omitted. Per partition on the page it runs one seed sum before the oldest requested entry and one ordered read from the
    /// oldest to the newest, then walks that span in memory, so the cost does not grow with one correlated sum per row.
    /// </summary>
    public static async Task<IReadOnlyDictionary<long, OwnerRunningTotal>> After(IQueryable<Row> ownerLedger, IReadOnlyCollection<long> entryIds, CancellationToken ct)
    {
        Dictionary<long, OwnerRunningTotal> totals = [];
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0) return totals;

        var targets = await ownerLedger.Where(r => ids.Contains(r.EntryId))
            .Select(r => new { r.PartitionId, r.EntryId, r.PostingDate }).ToListAsync(ct);

        // The queries share the scoped DbContext, so partitions are read one after another.
        foreach (var partition in targets.GroupBy(t => t.PartitionId))
        {
            var ordered = partition.OrderBy(t => t.PostingDate).ThenBy(t => t.EntryId).ToList();
            var partitionId = partition.Key;
            var (oldestDate, oldestId) = (ordered[0].PostingDate, ordered[0].EntryId);
            var (newestDate, newestId) = (ordered[^1].PostingDate, ordered[^1].EntryId);
            var rows = ownerLedger.Where(r => r.PartitionId == partitionId);

            var total = await rows.Where(r => r.PostingDate < oldestDate || r.PostingDate == oldestDate && r.EntryId < oldestId)
                .SumAsync(r => r.ValueChange, ct);
            var span = await rows
                .Where(r => r.PostingDate > oldestDate || r.PostingDate == oldestDate && r.EntryId >= oldestId)
                .Where(r => r.PostingDate < newestDate || r.PostingDate == newestDate && r.EntryId <= newestId)
                .OrderBy(r => r.PostingDate).ThenBy(r => r.EntryId)
                .Select(r => new { r.EntryId, r.PostingDate, r.ValueChange }).ToListAsync(ct);

            var wanted = partition.Select(t => t.EntryId).ToHashSet();
            foreach (var row in span)
            {
                total += row.ValueChange;
                if (wanted.Contains(row.EntryId))
                    totals[row.EntryId] = new(partitionId, row.PostingDate, row.ValueChange, total);
            }
        }
        return totals;
    }
}