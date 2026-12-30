using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Models;
using FinanceManager.Domain.Transactions.Cash.Entities;

namespace FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;

internal static class CashRulePreviewFilter
{
    public static IQueryable<CashEntry> Apply(IQueryable<CashEntry> entries,
        IReadOnlyCollection<ITransactionRuleCondition> conditions, bool sqlServer)
    {
        foreach (var condition in conditions)
        {
            if (condition is DirectionCondition flow)
                entries = ByDirection(entries, flow.Direction);
            else if (condition is AmountCondition amount)
            {
                entries = ByDirection(entries, amount.Direction);
                // SQL Server can round or overflow a parameter mapped to the cash column's decimal(18,2).
                // Keep those candidates for the exact rule comparison in .NET.
                if (!sqlServer || FitsSqlServerCashAmount(amount.Threshold))
                    entries = ByAmount(entries, amount);
            }
        }
        return entries;
    }

    private static bool FitsSqlServerCashAmount(decimal threshold) =>
        threshold <= 9_999_999_999_999_999.99m && decimal.Round(threshold, 2) == threshold;

    private static IQueryable<CashEntry> ByDirection(IQueryable<CashEntry> entries, TransactionDirection direction) =>
        direction switch
        {
            TransactionDirection.Income => entries.Where(entry => entry.ValueChange > 0),
            TransactionDirection.Expense => entries.Where(entry => entry.ValueChange < 0),
            TransactionDirection.Transfer => entries.Where(entry => entry.ValueChange == 0),
            _ => entries.Where(entry => false)
        };

    private static IQueryable<CashEntry> ByAmount(IQueryable<CashEntry> entries, AmountCondition amount)
    {
        // The sign filter is already in place. Compare the stored value directly, reversing comparisons for expenses.
        var expense = amount.Direction == TransactionDirection.Expense;
        var threshold = expense ? -amount.Threshold : amount.Threshold;
        return (amount.Comparison, expense) switch
        {
            (AmountComparison.LessThan, false) or (AmountComparison.GreaterThan, true) =>
                entries.Where(entry => entry.ValueChange < threshold),
            (AmountComparison.LessThanOrEqual, false) or (AmountComparison.GreaterThanOrEqual, true) =>
                entries.Where(entry => entry.ValueChange <= threshold),
            (AmountComparison.Equal, _) => entries.Where(entry => entry.ValueChange == threshold),
            (AmountComparison.GreaterThanOrEqual, false) or (AmountComparison.LessThanOrEqual, true) =>
                entries.Where(entry => entry.ValueChange >= threshold),
            (AmountComparison.GreaterThan, false) or (AmountComparison.LessThan, true) =>
                entries.Where(entry => entry.ValueChange > threshold),
            _ => entries.Where(entry => false)
        };
    }
}