using FinanceManager.Domain.Shared;

namespace FinanceManager.Components.Shared.Helpers;

public static class DateRangeHelper
{
    /// <summary>
    /// Selection key for a user-picked custom date range. Every range selector and
    /// every consumer comparing against it must use this constant — a mismatched
    /// literal silently falls through to the default range.
    /// </summary>
    public const string CustomRangeKey = "Custom";

    /// <summary>
    /// The text a range selector shows for <paramref name="selection"/>: the "Month" key reads as the name of the month
    /// its range starts in ("January", or "Jan" when <paramref name="compact"/>); every other key reads as itself.
    /// </summary>
    public static string GetDisplayName(string selection, DateTime start, bool compact = false) =>
        selection == "Month" ? start.ToString(compact ? "MMM" : "MMMM", DateFormatter.Culture) : selection;

    public static (DateTime Start, DateTime End) GetRange(
        string selection,
        DateTime? customStart,
        DateTime? customEnd,
        DateTime customFallbackStart,
        DateTime defaultStart,
        DateTime now)
    {
        if (selection == CustomRangeKey)
        {
            // Date pickers return midnight for the end day; extend it to end-of-day so
            // the selected day's entries are included, then clamp to now.
            var inclusiveEnd = customEnd is DateTime end ? end.Date.AddDays(1).AddTicks(-1) : now;
            return (customStart ?? customFallbackStart, inclusiveEnd < now ? inclusiveEnd : now);
        }

        var start = selection switch
        {
            "Month" => CalendarMonth.Of(now).Start(),
            "1M" => now.AddMonths(-1),
            "3M" => now.AddMonths(-3),
            "6M" => now.AddMonths(-6),
            "YTD" => new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            "1Y" => now.AddYears(-1),
            _ => defaultStart,
        };
        return (start, now);
    }

    public static DateTime? GetExpandedStart(DateTime selectedStart, DateTime? oldestEntry) =>
        oldestEntry is DateTime oldest && oldest < selectedStart ? oldest : null;

    /// <summary>Reads two picker days as local calendar days and returns the UTC instants of the start of the first and the end of the last.</summary>
    public static (DateTime StartUtc, DateTime EndUtc) LocalDaysToUtc(DateTime startDay, DateTime endDay)
    {
        var localStart = DateTime.SpecifyKind(startDay.Date, DateTimeKind.Local);
        var localEnd = DateTime.SpecifyKind(endDay.Date.AddDays(1).AddTicks(-1), DateTimeKind.Local);
        return (localStart.ToUniversalTime(), localEnd.ToUniversalTime());
    }

    /// <summary>
    /// A rolling window ending at <paramref name="now"/> that covers the last 31 calendar days,
    /// counting today — opened on 10 Aug this yields 11 Jul 00:00 (UTC) → now. Start is anchored to
    /// midnight so the first day buckets whole. Unlike the current calendar month this always
    /// carries about a month of history regardless of the day of the month, so charts are not nearly
    /// empty at month boundaries.
    /// </summary>
    public static (DateTime Start, DateTime End) GetLast31DaysRange(DateTime now)
    {
        var start = now.Date.AddDays(-30);
        return (start, now);
    }

    /// <summary>
    /// The range the overview pages — Dashboard, Assets and Liabilities — open with. It names the
    /// policy separately from the window it currently resolves to, so all three pages share one
    /// entry point and changing the default stays a single edit here rather than three. #700
    /// </summary>
    public static (DateTime Start, DateTime End) GetDefaultOverviewRange(DateTime now) =>
        GetLast31DaysRange(now);

    /// <summary>
    /// The range the Dashboard opens with: the same 31 days as <see cref="GetDefaultOverviewRange"/>,
    /// but ending at the end of today (UTC) rather than at <paramref name="now"/>. Entries posted today
    /// with a later time still count, and the range — and so the overview cache key — stays the same
    /// for the whole day instead of moving on every visit. It rolls over at UTC midnight.
    /// </summary>
    public static (DateTime Start, DateTime End) GetDefaultDashboardRange(DateTime now)
    {
        var (start, _) = GetDefaultOverviewRange(now);
        return (start, UtcDay.EndOf(now));
    }

    /// <summary>
    /// The range of a choice on the overview pages, in whole days from midnight on the first. "1M" is the range they open
    /// with, so choosing it again does not change the figures. A choice nobody knows gives that range too.
    /// </summary>
    public static (DateTime Start, DateTime End) GetOverviewRange(string selection, DateTime now)
    {
        var opening = GetDefaultOverviewRange(now);
        if (selection == "1M") return opening;
        var (start, end) = GetRange(selection, null, null, opening.Start, opening.Start, now);
        return (start.Date, end);
    }

    /// <summary>As <see cref="GetOverviewRange"/>, with "1M" ending where <see cref="GetDefaultDashboardRange"/> does.</summary>
    public static (DateTime Start, DateTime End) GetDashboardRange(string selection, DateTime now)
    {
        var range = GetOverviewRange(selection, now);
        return range == GetDefaultOverviewRange(now) ? GetDefaultDashboardRange(now) : range;
    }
}