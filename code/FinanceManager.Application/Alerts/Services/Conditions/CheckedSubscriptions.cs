using FinanceManager.Domain.Alerts.Entities;

namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>Reads and writes what a price alert has checked, as the fingerprint stored with the alert.</summary>
internal static class CheckedSubscriptions
{
    private const string _prefix = "SubscriptionPriceChange:Checked=";

    // Until #1329 an alert kept only the changes it had reported.
    private const string _reportedChangesPrefix = "SubscriptionPriceChange:Subs=";

    public static IReadOnlyDictionary<string, CheckedSubscription> Read(string? fingerprint)
    {
        var entries = fingerprint switch
        {
            not null when fingerprint.StartsWith(_prefix, StringComparison.Ordinal) =>
                fingerprint[_prefix.Length..].Split(',').Select(CheckedSubscription.Parse),
            not null when fingerprint.StartsWith(_reportedChangesPrefix, StringComparison.Ordinal) =>
                fingerprint[_reportedChangesPrefix.Length..].Split(',').Select(CheckedSubscription.ParseReportedChange),
            _ => []
        };
        return entries.OfType<CheckedSubscription>().DistinctBy(x => x.Id).ToDictionary(x => x.Id);
    }

    /// <summary>
    /// Writes as many subscriptions as fit the column. Compared prices of <paramref name="current"/> come first, as a reported
    /// change that is forgotten would fire again; then those with the newest payments.
    /// </summary>
    /// <param name="absent">Subscriptions that are not detected now, for example because their latest payments are not imported yet.</param>
    public static string Write(IEnumerable<CheckedSubscription> current, IEnumerable<CheckedSubscription> absent)
    {
        var entries = current.Select(x => (Entry: x, IsFirst: x.Comparison is not null))
            .Concat(absent.Select(x => (Entry: x, IsFirst: false)))
            .OrderByDescending(x => x.IsFirst)
            .ThenByDescending(x => x.Entry.LastChargeDate)
            .ThenBy(x => x.Entry.Id, StringComparer.Ordinal)
            .Select(x => x.Entry.ToString());

        var length = _prefix.Length;
        return _prefix + string.Join(',', entries.TakeWhile(x => (length += x.Length + 1) <= FinancialAlert.FingerprintMaxLength + 1));
    }
}