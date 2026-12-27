using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

public sealed partial class SignedEntryAmount
{
    private const decimal _maximum = 9_999_999_999_999_999.99m;

    public bool Outgoing { get; set; }
    public string Text { get; private set; } = string.Empty;

    public decimal? Value
    {
        get => TryRead(Text, out var magnitude) is null ? (Outgoing ? -magnitude : magnitude) : null;
        set
        {
            if (value is decimal amount)
                Outgoing = amount < 0;
            Text = value is decimal magnitude
                ? Math.Abs(magnitude).ToString("0.############################", CultureInfo.CurrentCulture)
                : string.Empty;
        }
    }

    public void SetText(string? input)
    {
        var text = input?.TrimStart() ?? string.Empty;
        if (text.StartsWith('-') || text.StartsWith('−'))
        {
            Outgoing = true;
            text = text[1..].TrimStart();
        }
        else if (text.StartsWith('+'))
        {
            Outgoing = false;
            text = text[1..].TrimStart();
        }

        Text = text;
    }

    internal static string? Validate(string? input) => TryRead(input, out _);

    private static string? TryRead(string? input, out decimal amount)
    {
        amount = 0;
        var text = input?.Trim().Replace('\u00a0', ' ').Replace('\u202f', ' ') ?? string.Empty;
        if (text.Length == 0) return "Enter a value.";
        if (text.Length > 64) return "The value is too large.";

        var dot = text.LastIndexOf('.');
        var comma = text.LastIndexOf(',');
        var separator = dot > comma ? '.' : ',';
        var decimalIndex = Math.Max(dot, comma);
        // A single punctuation mark is always decimal. Repeated marks can only be whole-number grouping.
        if (dot < 0 || comma < 0)
        {
            if (decimalIndex >= 0 && text.IndexOf(separator) != decimalIndex)
                decimalIndex = -1;
        }

        var whole = decimalIndex < 0 ? text : text[..decimalIndex];
        var fraction = decimalIndex < 0 ? string.Empty : text[(decimalIndex + 1)..];
        if (!WholeNumber().IsMatch(whole) && !(whole.Length == 0 && fraction.Length > 0) ||
            fraction.Any(c => !char.IsAsciiDigit(c)))
            return "Enter a number. Use spaces to group thousands.";
        if (fraction.Length > 2) return "Use up to two decimal places.";

        var normalized = whole.Replace(" ", "").Replace(",", "").Replace(".", "") + "." + fraction;
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) || amount > _maximum)
            return "The value is too large.";

        return null;
    }

    [GeneratedRegex(@"^(?:[0-9]+|[0-9]{1,3}([ ,.])[0-9]{3}(?:\1[0-9]{3})*)\z")]
    private static partial Regex WholeNumber();
}