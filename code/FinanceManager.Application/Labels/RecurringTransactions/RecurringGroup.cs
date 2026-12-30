using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Entries of one merchant that repeat on a cadence.</summary>
/// <param name="CurrentPriceEntries">
/// The entries at the latest price. All of them, unless the series was joined over a price change (<see cref="RecurringPriceChanges"/>).
/// </param>
/// <param name="PreviousReferenceAmounts">Reference amount of every earlier price, oldest first; empty without a joined price change.</param>
internal sealed record RecurringGroup(
    IReadOnlyList<RecurringEntry> Entries,
    IReadOnlyList<RecurringOccurrence> Occurrences,
    RecurringCadence Cadence,
    bool HasSteadyAmount,
    bool IsOnSchedule,
    IReadOnlyList<RecurringEntry> CurrentPriceEntries,
    IReadOnlyList<decimal> PreviousReferenceAmounts)
{
    /// <summary>The entries as a repeating group; null when they have no cadence or are too few for it.</summary>
    public static RecurringGroup? Create(IReadOnlyList<RecurringEntry> entries) =>
        Create(entries, RecurringOccurrence.FromEntries(entries));

    /// <summary>Creates a group from entries and their already grouped charges in ascending date order.</summary>
    public static RecurringGroup? Create(IReadOnlyList<RecurringEntry> entries, IReadOnlyList<RecurringOccurrence> occurrences)
    {
        var dates = occurrences.Select(x => x.Date).ToList();
        if (RecurringCadenceRules.DetectFromDates(dates) is not RecurringCadence cadence) return null;
        if (occurrences.Count < RecurringCadenceRules.MinimumOccurrences(cadence)) return null;

        // Charges split on one day are steady in total; two equal charges on one day are steady one by one.
        var hasSteadyAmount = RecurringAmounts.AreSteady(occurrences.Select(x => x.Amount).ToList())
            || RecurringAmounts.AreSteady(entries.Select(x => x.Amount).ToList());
        // Fewer varying amounts than this cannot show a schedule.
        var isOnSchedule = (hasSteadyAmount || occurrences.Count >= RecurringCadenceRules.MinimumOccurrencesForVaryingAmounts(cadence))
            && RecurringCadenceRules.IsOnSchedule(dates, cadence, hasSteadyAmount);

        return new(entries, occurrences, cadence, hasSteadyAmount, isOnSchedule, entries, []);
    }
}