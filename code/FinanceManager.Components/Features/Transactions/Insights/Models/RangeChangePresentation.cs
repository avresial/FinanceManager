using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Dashboard.Dtos;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>The Range change card's wording: titles, line labels and signed amounts.</summary>
public static class RangeChangePresentation
{
    /// <summary>"Range change · 3M"; a custom range only says "Range change", because its dates already sit under the title.</summary>
    public static string Title(string rangeLabel) =>
        string.IsNullOrWhiteSpace(rangeLabel) || rangeLabel == DateRangeHelper.CustomRangeKey ? "Range change" : $"Range change · {rangeLabel}";

    /// <summary>"Cash · PLN", "Bonds", "Trades · USD" or "Dividends · USD".</summary>
    public static string Label(RangeChangeLine line) => line.Kind switch
    {
        TransactionKind.Bond => "Bonds",
        TransactionKind.Investment => WithCurrency("Trades", line.Currency),
        TransactionKind.Dividend => WithCurrency("Dividends", line.Currency),
        _ => WithCurrency("Cash", line.Currency),
    };

    /// <summary>A signed amount in the line's currency, or signed units for bonds, e.g. "+1,250.00 PLN", "-3 units".</summary>
    public static string FormatNet(RangeChangeLine line) => line.Kind == TransactionKind.Bond
        ? $"{AmountSign.PrefixFor(line.Net)}{UnitsFormatter.Format(line.Net)} units"
        : MoneyFormatter.FormatSigned(line.Net, line.Currency);

    /// <summary>"1 transaction", "12 transactions".</summary>
    public static string CountText(int count) => count == 1 ? "1 transaction" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} transactions";

    private static string WithCurrency(string kind, string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? kind : $"{kind} · {currency}";
}