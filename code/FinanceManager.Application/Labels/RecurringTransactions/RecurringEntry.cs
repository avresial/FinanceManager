namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>One transaction considered for recurrence detection; <see cref="Amount"/> is always positive.</summary>
internal sealed record RecurringEntry(string Merchant, DateTime Date, decimal Amount, long EntryId)
{
    /// <summary>Code of the currency, needed only where entries in several currencies are analysed together.</summary>
    public string Currency { get; init; } = string.Empty;
}