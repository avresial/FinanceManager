namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Everything charged on one day by one series; several entries on a day are one charge with their total.</summary>
internal sealed record RecurringOccurrence(DateTime Date, IReadOnlyList<RecurringEntry> Entries)
{
    public decimal Amount { get; } = Entries.Sum(x => x.Amount);

    public static List<RecurringOccurrence> FromEntries(IEnumerable<RecurringEntry> entries) =>
        entries
            .GroupBy(x => x.Date.Date)
            .Select(day => new RecurringOccurrence(day.Key, day.ToList()))
            .OrderBy(x => x.Date)
            .ToList();
}