namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Entries of one merchant with similar amounts, whether or not they repeat.</summary>
internal sealed class RecurringCluster(IReadOnlyList<RecurringEntry> entries)
{
    public string Merchant { get; } = entries[0].Merchant;

    public IReadOnlyList<RecurringOccurrence> Occurrences { get; } = RecurringOccurrence.FromEntries(entries);

    public RecurringGroup? Group { get; } = RecurringGroup.Create(entries);
}