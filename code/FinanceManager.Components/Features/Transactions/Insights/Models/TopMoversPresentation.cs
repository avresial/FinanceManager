using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Dashboard;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>The Top movers card's wording: each entry's title, "dd MMM · detail" line and signed native amount.</summary>
public static class TopMoversPresentation
{
    /// <summary>Cash: the description, counterparty or first label; bonds: the bond name; trades: the ticker; dividends: the holding.</summary>
    public static string Title(TransactionMoverDto mover) => mover.Kind switch
    {
        TransactionKindDto.Bond => Fallback(mover.Title, "Bond"),
        TransactionKindDto.Investment => Fallback(mover.Title, "Trade"),
        TransactionKindDto.Dividend => Fallback(mover.Title, "Dividend"),
        _ => Fallback(mover.Title, Fallback(mover.Detail, "Transaction")),
    };

    /// <summary>"5 Dec · Groceries" for cash and bonds (or "Uncategorised"), "5 Dec · Buy" for trades, "5 Dec · Dividend" for dividends.</summary>
    public static string Subtitle(TransactionMoverDto mover) => $"{DateFormatter.FormatDayMonth(mover.Date)} · {Detail(mover)}";

    public static string RegisterTitle(TransactionMoverDto mover) => mover.Kind == TransactionKindDto.Investment
        ? $"{Title(mover)} · {Detail(mover)}"
        : Title(mover);

    /// <summary>A signed amount in the entry's currency, or signed units for bonds, e.g. "+1,250.00 PLN", "-3 units".</summary>
    public static string Amount(TransactionMoverDto mover) => mover.Kind == TransactionKindDto.Bond
        ? $"{AmountSign.PrefixFor(mover.Amount)}{UnitsFormatter.Format(mover.Amount)} units"
        : MoneyFormatter.FormatSigned(mover.Amount, mover.Currency);

    /// <summary>"USD entries not ranked: no exchange rate."; null when every currency could be ranked.</summary>
    public static string? UnrankedNote(IReadOnlyList<string> currencies) => currencies.Count == 0
        ? null
        : $"{string.Join(", ", currencies)} entries not ranked: no exchange rate.";

    /// <summary>"1 trade not ranked: no price."; null when every trade had a price.</summary>
    public static string? UnpricedNote(int trades) => trades switch
    {
        <= 0 => null,
        1 => "1 trade not ranked: no price.",
        _ => $"{trades.ToString("N0", CultureInfo.InvariantCulture)} trades not ranked: no price.",
    };

    private static string Detail(TransactionMoverDto mover) => mover.Kind switch
    {
        TransactionKindDto.Investment => Fallback(mover.Detail, mover.Amount >= 0m ? "Sell" : "Buy"),
        TransactionKindDto.Dividend => "Dividend",
        _ => Fallback(mover.Detail, "Uncategorised"),
    };

    private static string Fallback(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}