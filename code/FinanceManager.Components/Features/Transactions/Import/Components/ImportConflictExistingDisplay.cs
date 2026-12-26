namespace FinanceManager.Components.Features.Transactions.Import.Components;

internal static class ImportConflictExistingDisplay
{
    // Posting dates match at second precision, matching conflict detection.
    public static DateTime TruncateToSecond(DateTime date) =>
        new(date.Year, date.Month, date.Day, date.Hour, date.Minute, date.Second);

    // Only surplus conflicts carry a match count, so a positive count selects them.
    public static IReadOnlyList<(TEntry Entry, int Count)> GroupSurplusMatches<TConflict, TEntry, TKey>(
        IEnumerable<TConflict> conflicts,
        Func<TConflict, TEntry?> getImportEntry,
        Func<TConflict, int> getExistingMatchCount,
        Func<TEntry, TKey> keySelector)
        where TEntry : class
    {
        return conflicts
            .Where(c => getExistingMatchCount(c) > 0 && getImportEntry(c) is not null)
            .GroupBy(c => keySelector(getImportEntry(c)!))
            .Select(g => (getImportEntry(g.First())!, getExistingMatchCount(g.First())))
            .ToList();
    }

}