using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// Gap ranges, minimum occurrence counts, staleness limits and monthly normalisation for each
/// <see cref="RecurringCadence"/>.
/// </summary>
internal static class RecurringCadenceRules
{
    // A charge moved by a weekend or a holiday, or tied to the last working day of a month, lands up to
    // 5 days from the date the previous charge points to (26 February to 31 March).
    public const int MonthBasedToleranceDays = 5;

    // Two days cover a weekend shift. That is most of the 5-10 day weekly range, so amounts that vary get one.
    private const int _weeklyToleranceDays = 2;
    private const int _weeklyVaryingAmountToleranceDays = 1;

    /// <summary>The cadence of the gaps between distinct, ascending dates; null when there is none.</summary>
    public static RecurringCadence? DetectFromDates(IReadOnlyList<DateTime> dates) =>
        dates.Count < 2
            ? null
            : Detect(dates.Zip(dates.Skip(1), (previous, current) => (current - previous).TotalDays).ToList());

    /// <summary>
    /// The cadence whose gap range contains the median gap, provided at least 70% of all gaps fall
    /// inside that range; otherwise null.
    /// </summary>
    public static RecurringCadence? Detect(IReadOnlyList<double> gaps)
    {
        var ordered = gaps.Order().ToList();
        var median = ordered[ordered.Count / 2];
        RecurringCadence? cadence = median switch
        {
            >= 5 and <= 10 => RecurringCadence.Weekly,
            >= 20 and <= 45 => RecurringCadence.Monthly,
            >= 70 and <= 110 => RecurringCadence.Quarterly,
            >= 330 and <= 400 => RecurringCadence.Annual,
            _ => null
        };
        if (cadence is null) return null;

        var regularGaps = gaps.Count(gap => cadence.Value switch
        {
            RecurringCadence.Weekly => gap is >= 5 and <= 10,
            RecurringCadence.Monthly => gap is >= 20 and <= 45,
            RecurringCadence.Quarterly => gap is >= 70 and <= 110,
            RecurringCadence.Annual => gap is >= 330 and <= 400,
            _ => false
        });

        return regularGaps * 10 >= gaps.Count * 7 ? cadence : null;
    }

    /// <summary>
    /// True when at least 70% of the dates land close to where the cadence puts them, counted from the
    /// previous date. Stricter than <see cref="Detect"/>, which accepts any gap of roughly the right length.
    /// </summary>
    public static bool IsOnSchedule(IReadOnlyList<DateTime> dates, RecurringCadence cadence, bool hasSteadyAmount)
    {
        var tolerance = ToleranceDays(cadence, hasSteadyAmount);
        var onSchedule = dates
            .Zip(dates.Skip(1), (previous, current) => Math.Abs((current - cadence.Advance(previous)).TotalDays))
            .Count(deviation => deviation <= tolerance);

        return onSchedule * 10 >= (dates.Count - 1) * 7;
    }

    /// <summary>
    /// True when <paramref name="date"/> is where the charge after <paramref name="previous"/> is expected in a series with a
    /// steady amount.
    /// </summary>
    public static bool IsNextCharge(DateTime previous, DateTime date, RecurringCadence cadence) =>
        Math.Abs((date.Date - cadence.Advance(previous.Date)).TotalDays) <= ToleranceDays(cadence, hasSteadyAmount: true);

    /// <summary>Every date for which <see cref="IsNextCharge"/> is true.</summary>
    public static IEnumerable<DateTime> NextChargeDates(DateTime previous, RecurringCadence cadence)
    {
        var tolerance = ToleranceDays(cadence, hasSteadyAmount: true);
        return Enumerable.Range(-tolerance, 2 * tolerance + 1).Select(days => cadence.Advance(previous.Date).AddDays(days));
    }

    private static int ToleranceDays(RecurringCadence cadence, bool hasSteadyAmount) =>
        cadence is not RecurringCadence.Weekly
            ? MonthBasedToleranceDays
            : hasSteadyAmount ? _weeklyToleranceDays : _weeklyVaryingAmountToleranceDays;

    public static int MinimumOccurrences(RecurringCadence cadence) =>
        cadence is RecurringCadence.Weekly ? 4 : cadence is RecurringCadence.Monthly ? 3 : 2;

    /// <summary>
    /// Two similar but different amounts a quarter apart are too weak. Annual keeps two, because the
    /// analysed history rarely holds a third yearly charge.
    /// </summary>
    public static int MinimumOccurrencesForVaryingAmounts(RecurringCadence cadence) =>
        cadence is RecurringCadence.Quarterly ? 3 : MinimumOccurrences(cadence);

    /// <summary>How long after the last occurrence a pattern still counts as active.</summary>
    public static TimeSpan MaximumAge(RecurringCadence cadence) =>
        cadence switch
        {
            RecurringCadence.Weekly => TimeSpan.FromDays(21),
            RecurringCadence.Monthly => TimeSpan.FromDays(60),
            RecurringCadence.Quarterly => TimeSpan.FromDays(150),
            RecurringCadence.Annual => TimeSpan.FromDays(450),
            _ => TimeSpan.Zero
        };

    public static decimal ToMonthly(decimal amountPerOccurrence, RecurringCadence cadence) =>
        Math.Round(cadence switch
        {
            RecurringCadence.Weekly => amountPerOccurrence * 52m / 12m,
            RecurringCadence.Monthly => amountPerOccurrence,
            RecurringCadence.Quarterly => amountPerOccurrence / 3m,
            RecurringCadence.Annual => amountPerOccurrence / 12m,
            _ => amountPerOccurrence
        }, 2);
}