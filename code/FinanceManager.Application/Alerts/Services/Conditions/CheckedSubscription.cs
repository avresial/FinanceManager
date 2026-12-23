using System.Globalization;

namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>What a price alert has checked of one subscription.</summary>
/// <param name="Id">Start of the subscription id; short, because all subscriptions of an alert share one column.</param>
/// <param name="LastChargeDate">Date of the newest payment that was checked.</param>
/// <param name="Comparison">How that payment was compared, kept so later checks give the same answer; null when its price was not new in any way.</param>
internal sealed record CheckedSubscription(string Id, DateTime LastChargeDate, CheckedPrice? Comparison)
{
    private const string _dateFormat = "yyyyMMdd";
    private const char _reportedMark = '!';

    public static string IdOf(Guid patternId) => patternId.ToString("N")[..8];

    public override string ToString()
    {
        var checkedUntil = string.Create(CultureInfo.InvariantCulture, $"{Id}:{LastChargeDate.ToString(_dateFormat, CultureInfo.InvariantCulture)}");
        return Comparison is null
            ? checkedUntil
            : string.Create(CultureInfo.InvariantCulture,
                $"{checkedUntil}:{Comparison.From:F2}>{Comparison.To:F2}{(Comparison.IsReported ? _reportedMark : string.Empty)}");
    }

    /// <summary>Reads what <see cref="ToString"/> writes; null for anything else.</summary>
    public static CheckedSubscription? Parse(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is not (2 or 3) || parts[0].Length == 0 || !TryParseDate(parts[1], out var date)) return null;
        if (parts.Length == 2) return new(parts[0], date, null);

        var isReported = parts[2].EndsWith(_reportedMark);
        return TryParsePrices(parts[2].TrimEnd(_reportedMark), ">", out var from, out var to)
            ? new(parts[0], date, new(from, to, isReported))
            : null;
    }

    /// <summary>Reads a change as alerts stored it before they remembered every subscription: "{id}:40.00->46.00:20260715".</summary>
    public static CheckedSubscription? ParseReportedChange(string value) =>
        value.Split(':') is [var id, var prices, var date]
        && Guid.TryParse(id, out var patternId)
        && TryParsePrices(prices, "->", out var from, out var to)
        && TryParseDate(date, out var lastChargeDate)
            ? new(IdOf(patternId), lastChargeDate, new(from, to, IsReported: true))
            : null;

    private static bool TryParseDate(string value, out DateTime date) =>
        DateTime.TryParseExact(value, _dateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryParsePrices(string value, string separator, out decimal from, out decimal to)
    {
        (from, to) = (0m, 0m);
        return value.Split(separator) is [var first, var second]
            && decimal.TryParse(first, NumberStyles.Number, CultureInfo.InvariantCulture, out from)
            && decimal.TryParse(second, NumberStyles.Number, CultureInfo.InvariantCulture, out to);
    }
}