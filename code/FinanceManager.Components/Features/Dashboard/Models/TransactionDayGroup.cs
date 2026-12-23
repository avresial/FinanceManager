namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>The entries of one UTC day, under one day header.</summary>
/// <param name="IsPartial">True when the day may continue beyond the loaded entries, so its net is a running sum.</param>
public sealed record TransactionDayGroup(DateTime Day, IReadOnlyList<TransactionHistoryItem> Items, bool IsPartial)
{
    // The feed is newest first, so only the oldest loaded day can continue on the next page; while a next cursor
    // exists that day is marked partial and its header net reads as a running sum, not the day's total.
    public static List<TransactionDayGroup> Build(IEnumerable<TransactionHistoryItem> entries, bool lastDayMayContinue)
    {
        List<TransactionDayGroup> groups =
        [
            .. entries.GroupBy(entry => entry.Date.Date).Select(day => new TransactionDayGroup(day.Key, [.. day], IsPartial: false))
        ];
        if (lastDayMayContinue && groups.Count > 0)
            groups[^1] = groups[^1] with { IsPartial = true };
        return groups;
    }
}