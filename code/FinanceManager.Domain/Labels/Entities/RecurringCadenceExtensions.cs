namespace FinanceManager.Domain.Labels.Entities;

public static class RecurringCadenceExtensions
{
    /// <summary>
    /// Moves <paramref name="date"/> by <paramref name="periods"/> cadence periods; negative goes back. Pass all periods in
    /// one call when counting from a fixed date: stepping one month at a time turns 31 Jan into 28 Feb and then 28 Mar.
    /// </summary>
    public static DateTime Advance(this RecurringCadence cadence, DateTime date, int periods = 1) =>
        cadence switch
        {
            RecurringCadence.Weekly => date.AddDays(7 * periods),
            RecurringCadence.Monthly => date.AddMonths(periods),
            RecurringCadence.Quarterly => date.AddMonths(3 * periods),
            RecurringCadence.Annual => date.AddYears(periods),
            _ => date
        };
}