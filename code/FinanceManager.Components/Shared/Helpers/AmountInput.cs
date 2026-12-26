using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceManager.Components.Shared.Helpers;

/// <summary>Reads an amount as people type it.</summary>
public static partial class AmountInput
{
    /// <summary>
    /// Reads 1,250.50 as the app writes it, and also 1 250,50 and 1.250,50. A comma before exactly three digits stands for
    /// thousands, because the app itself writes them that way. Anything that could mean something else is no number: null.
    /// </summary>
    public static decimal? Parse(string text)
    {
        var number = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        if (CommaThousands.IsMatch(number)) number = number.Replace(",", string.Empty);
        else if (DotThousands.IsMatch(number)) number = number.Replace(".", string.Empty);
        else if (!Ungrouped.IsMatch(number)) return null;

        return decimal.TryParse(number.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount) ? amount : null;
    }

    [GeneratedRegex(@"^[+-]?[1-9][0-9]{0,2}(,[0-9]{3})+(\.[0-9]*)?$")]
    private static partial Regex CommaThousands { get; }

    [GeneratedRegex(@"^[+-]?[1-9][0-9]{0,2}((\.[0-9]{3})+,[0-9]*|(\.[0-9]{3}){2,})$")]
    private static partial Regex DotThousands { get; }

    [GeneratedRegex("^[+-]?([0-9]+([.,][0-9]*)?|[.,][0-9]+)$")]
    private static partial Regex Ungrouped { get; }
}