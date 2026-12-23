using FinanceManager.Domain.Alerts.Entities;

namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>What a price alert has checked, read from and written to the fingerprint stored with the alert.</summary>
/// <param name="ById">The remembered subscriptions.</param>
/// <param name="IsIncomplete">
/// True when some did not fit. A subscription that is not remembered may then have been reported before.
/// </param>
internal sealed record CheckedSubscriptions(IReadOnlyDictionary<string, CheckedSubscription> ById, bool IsIncomplete)
{
    private const string _prefix = "PriceChecks=";
    private const string _incompleteMark = ",+";

    // Until #1329 an alert kept only the changes it had reported.
    private const string _reportedChangesPrefix = "SubscriptionPriceChange:Subs=";

    public static CheckedSubscriptions Read(string? fingerprint)
    {
        var entries = fingerprint switch
        {
            not null when fingerprint.StartsWith(_prefix, StringComparison.Ordinal) =>
                fingerprint[_prefix.Length..].Split(',').Select(CheckedSubscription.Parse),
            not null when fingerprint.StartsWith(_reportedChangesPrefix, StringComparison.Ordinal) =>
                fingerprint[_reportedChangesPrefix.Length..].Split(',').Select(CheckedSubscription.ParseReportedChange),
            _ => []
        };
        return new(
            entries.OfType<CheckedSubscription>().DistinctBy(x => x.Id).ToDictionary(x => x.Id),
            fingerprint?.StartsWith(_prefix, StringComparison.Ordinal) is true && fingerprint.EndsWith(_incompleteMark, StringComparison.Ordinal));
    }

    /// <summary>
    /// Writes as many subscriptions as fit the column: first the reported changes of <paramref name="current"/>, which stay
    /// visible, then the date of every other one, newest first. What is left goes to the prices of changes that did not match.
    /// </summary>
    /// <param name="absent">Subscriptions that are not detected now, for example because their latest payments are not imported yet.</param>
    public static string Write(IEnumerable<CheckedSubscription> current, IEnumerable<CheckedSubscription> absent)
    {
        var ordered = current.Select(x => (Entry: x, IsReported: x.Comparison is { IsReported: true }))
            .Concat(absent.Select(x => (Entry: x, IsReported: false)))
            .OrderByDescending(x => x.IsReported)
            .ThenByDescending(x => x.Entry.LastChargeDate)
            .ThenBy(x => x.Entry.Id, StringComparer.Ordinal)
            .ToList();

        // The first entry has no separator, which is counted all the same.
        var available = FinancialAlert.FingerprintMaxLength - _prefix.Length - _incompleteMark.Length;
        var written = new List<(CheckedSubscription Entry, string Text)>();
        foreach (var (entry, isReported) in ordered)
        {
            var text = isReported ? entry.ToString() : entry.ToShortString();
            if (text.Length + 1 > available) continue;
            available -= text.Length + 1;
            written.Add((entry, text));
        }

        for (var i = 0; i < written.Count; i++)
        {
            var (entry, text) = written[i];
            var added = entry.ToString().Length - text.Length;
            if (added > available) continue;
            available -= added;
            written[i] = (entry, entry.ToString());
        }

        return _prefix + string.Join(',', written.Select(x => x.Text)) + (written.Count < ordered.Count ? _incompleteMark : string.Empty);
    }
}