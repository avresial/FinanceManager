using System.Globalization;

namespace FinanceManager.Components.Shared.Helpers;

/// <summary>
/// Formats bond unit counts (<c>2.5</c>, up to four decimals, no grouping) with a fixed culture, so the bond rows and
/// the Transactions day net read the same on every machine, like <see cref="MoneyFormatter"/>.
/// </summary>
public static class UnitsFormatter
{
    public static string Format(decimal units) => units.ToString("0.####", CultureInfo.InvariantCulture);
}