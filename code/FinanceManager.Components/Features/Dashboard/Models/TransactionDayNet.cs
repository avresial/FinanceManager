using FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// The net of one day of the Transactions page, per unit of measure: cash changes, trade cash impacts and dividends received are summed
/// per currency (a plain sum across currencies would be wrong), and bond changes are summed in units. Each part is the
/// sum of the same figure its rows show.
/// </summary>
public static class TransactionDayNet
{
    /// <summary>Currencies in the order they first appear among <paramref name="items"/>, then bond units.</summary>
    public static IReadOnlyList<DayNetPart> Calculate(IEnumerable<TransactionHistoryItem> items)
    {
        List<string> currencies = [];
        Dictionary<string, decimal> byCurrency = new(StringComparer.OrdinalIgnoreCase);
        decimal? units = null;

        foreach (var item in items)
        {
            switch (item)
            {
                case CurrencyTransactionHistoryItem cash:
                    Add(cash.Currency, cash.Entry.ValueChange);
                    break;
                case InvestmentTransactionHistoryItem trade:
                    Add(trade.Transaction.Currency, InvestmentCashImpact.Of(trade.Transaction));
                    break;
                // Like a trade's cash impact, the cash received shown on the row, in its payout currency.
                case DividendTransactionHistoryItem dividend:
                    Add(dividend.Payment.Currency, dividend.Payment.Amount);
                    break;
                case BondTransactionHistoryItem bond:
                    units = (units ?? 0m) + bond.Entry.ValueChange;
                    break;
            }
        }

        List<DayNetPart> parts = [.. currencies.Select(currency => new DayNetPart(byCurrency[currency], currency))];
        if (units is decimal unitNet) parts.Add(new DayNetPart(unitNet, null));
        return parts;

        void Add(string currency, decimal amount)
        {
            if (!byCurrency.TryGetValue(currency, out var sum)) currencies.Add(currency);
            byCurrency[currency] = sum + amount;
        }
    }
}