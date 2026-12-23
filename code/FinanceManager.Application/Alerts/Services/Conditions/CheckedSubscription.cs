using System.Buffers.Binary;
using System.Globalization;

namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>
/// What a price alert has checked of one subscription. All subscriptions of an alert share one column, so the text form is short:
/// id, days and price are base 36, which stays unambiguous in a database that ignores case.
/// </summary>
/// <param name="Id">Short form of the subscription id, see <see cref="IdOf"/>.</param>
/// <param name="LastChargeDate">Date of the newest payment that was checked.</param>
/// <param name="Comparison">What the price of that payment was compared with; null when it was not a change.</param>
internal sealed record CheckedSubscription(string Id, DateTime LastChargeDate, CheckedPrice? Comparison)
{
    private const string _digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const int _idLength = 6;
    private const long _idCount = 36L * 36 * 36 * 36 * 36 * 36;
    private const int _dateLength = 3;
    private const char _reportedMark = '!';
    private static readonly DateTime _firstDate = new(2000, 1, 1);

    public static string IdOf(Guid patternId) =>
        Encode(BinaryPrimitives.ReadUInt32BigEndian(patternId.ToByteArray(bigEndian: true)) % _idCount).PadLeft(_idLength, '0');

    /// <summary>Id and date only.</summary>
    public string ToShortString() => Id + Encode((long)(LastChargeDate - _firstDate).TotalDays).PadLeft(_dateLength, '0');

    public override string ToString() => Comparison is null
        ? ToShortString()
        : ToShortString() + Encode((long)(Comparison.From * 100m)) + (Comparison.IsReported ? _reportedMark : string.Empty);

    /// <summary>Reads both text forms; null for anything else.</summary>
    public static CheckedSubscription? Parse(string value)
    {
        const int shortLength = _idLength + _dateLength;
        if (value.Length < shortLength || Decode(value[_idLength..shortLength]) is not long days) return null;

        var (id, date) = (value[.._idLength], _firstDate.AddDays(days));
        if (value.Length == shortLength) return new(id, date, null);

        return Decode(value[shortLength..].TrimEnd(_reportedMark)) is long price
            ? new(id, date, new(price / 100m, value.EndsWith(_reportedMark)))
            : null;
    }

    /// <summary>Reads a change as alerts stored it before they remembered every subscription: "{id}:40.00->46.00:20260715".</summary>
    public static CheckedSubscription? ParseReportedChange(string value) =>
        value.Split(':') is [var id, var prices, var date]
        && Guid.TryParse(id, out var patternId)
        && decimal.TryParse(prices.Split("->")[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var from)
        && DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastChargeDate)
            ? new(IdOf(patternId), lastChargeDate, new(from, IsReported: true))
            : null;

    private static string Encode(long value)
    {
        var text = string.Empty;
        do
        {
            text = _digits[(int)(value % _digits.Length)] + text;
            value /= _digits.Length;
        }
        while (value > 0);
        return text;
    }

    // 11 digits are far above any price and cannot overflow.
    private static long? Decode(string text) =>
        text.Length is > 0 and <= 11 && text.All(x => _digits.Contains(x))
            ? text.Aggregate(0L, (value, digit) => value * _digits.Length + _digits.IndexOf(digit))
            : null;
}