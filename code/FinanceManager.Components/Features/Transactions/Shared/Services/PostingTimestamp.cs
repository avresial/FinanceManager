namespace FinanceManager.Components.Features.Transactions.Shared.Services;

/// <summary>
/// The entry forms edit a local wall-clock date and time, while posting dates are stored as UTC and the rows show them in local time.
/// </summary>
internal static class PostingTimestamp
{
    /// <summary>The local date and time to prefill a new entry with, truncated to the minute.</summary>
    public static (DateTime Date, TimeSpan Time) LocalNow(DateTime utcNow)
    {
        var local = utcNow.ToLocalTime();
        return (local.Date, new TimeSpan(local.Hour, local.Minute, 0));
    }

    /// <summary>
    /// Combines the picked date and time into a local-kind timestamp, so it is sent with its UTC offset and the server stores the
    /// right instant. An unspecified kind is read in the API host's local time,
    /// which shifts the time whenever the host and the browser are in different zones.
    /// </summary>
    public static DateTime FromLocal(DateTime date, TimeSpan time) =>
        new DateTime(date.Year, date.Month, date.Day, 0, 0, 0, DateTimeKind.Local).Add(time);

    /// <summary>
    /// The timestamp to send for an edited entry: the stored instant when the picked local date and time still show it (at the
    /// form's whole-second precision), otherwise <see cref="FromLocal"/>. Rebuilding an unchanged time from the wall clock would
    /// drop sub-second precision and move an entry from the repeated hour of a DST fall-back to its other occurrence. A time the
    /// user changes into that repeated hour is ambiguous; the form offers no offset choice, so it resolves to the standard-time
    /// (later) occurrence, as .NET does for ambiguous local times.
    /// </summary>
    public static DateTime FromEdit(DateTime date, TimeSpan time, DateTime stored)
    {
        var shown = stored.ToLocalTime();
        var shownTime = new TimeSpan(shown.Hour, shown.Minute, shown.Second);
        return shown.Date == date.Date && shownTime == time ? stored : FromLocal(date, time);
    }
}