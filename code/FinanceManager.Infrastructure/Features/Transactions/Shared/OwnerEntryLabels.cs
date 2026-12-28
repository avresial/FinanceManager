using FinanceManager.Domain.Labels.Entities;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Transactions.Shared;

/// <summary>
/// Streams flattened entry-label-classification rows into a per-entry map while reusing one
/// <see cref="FinancialLabel"/> instance per distinct label id so large history reads avoid
/// split-query duplication and per-row label/classification allocation spikes.
/// </summary>
internal static class OwnerEntryLabels
{
    internal sealed class Row
    {
        public long EntryId { get; init; }
        public int LabelId { get; init; }
        public string LabelName { get; init; } = string.Empty;
        public int? ClassificationId { get; init; }
        public string? ClassificationKind { get; init; }
        public string? ClassificationValue { get; init; }
    }

    public static async Task<Dictionary<long, List<FinancialLabel>>> ReadByEntry(IQueryable<Row> rows, CancellationToken ct)
    {
        Dictionary<long, List<FinancialLabel>> byEntry = [];
        Dictionary<int, FinancialLabel> labelsById = [];
        Dictionary<int, HashSet<int>> seenClassifications = [];

        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!labelsById.TryGetValue(row.LabelId, out var label))
            {
                label = new FinancialLabel
                {
                    Id = row.LabelId,
                    Name = row.LabelName,
                    Classifications = []
                };
                labelsById[row.LabelId] = label;
            }

            if (row.ClassificationId is int classificationId)
            {
                if (!seenClassifications.TryGetValue(row.LabelId, out var seen))
                {
                    seen = [];
                    seenClassifications[row.LabelId] = seen;
                }

                if (seen.Add(classificationId))
                {
                    label.Classifications.Add(new FinancialLabelClassification
                    {
                        Id = classificationId,
                        LabelId = row.LabelId,
                        Kind = row.ClassificationKind ?? string.Empty,
                        Value = row.ClassificationValue ?? string.Empty
                    });
                }
            }

            if (!byEntry.TryGetValue(row.EntryId, out var entryLabels))
            {
                entryLabels = [];
                byEntry[row.EntryId] = entryLabels;
            }

            if (!entryLabels.Contains(label))
                entryLabels.Add(label);
        }

        return byEntry;
    }
}