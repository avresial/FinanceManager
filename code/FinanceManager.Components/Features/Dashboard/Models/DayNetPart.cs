using FinanceManager.Components.Shared.Helpers;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>One part of a day's net: a signed amount in <paramref name="Currency"/>, or bond units when it is null.</summary>
public record DayNetPart(decimal Amount, string? Currency)
{
    public bool IsUnits => Currency is null;

    /// <summary>The amount at its displayed precision, so the sign colour never disagrees with the text (e.g. -0.001 shows as 0.00).</summary>
    public decimal DisplayedAmount => IsUnits ? Math.Round(Amount, 4) : Math.Round(Amount, 2, MidpointRounding.AwayFromZero);

    public string Text => IsUnits
        ? $"{AmountSign.PrefixFor(DisplayedAmount)}{DisplayedAmount.ToString("0.####", CultureInfo.InvariantCulture)} units"
        : MoneyFormatter.FormatSigned(Amount, Currency);
}