using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.MoneyFlow.NetWorth;

/// <summary>
/// A user has had a liability when a currency's pooled cash balance ended any UTC day below zero, and an asset when one ended a day
/// above zero or any bond entry, trade or dividend is recorded.
/// </summary>
/// <remarks>
/// Day ends match the Liabilities and Assets charts. Within a day the order of imported entries is arbitrary, so a balance between
/// two of them could look like a debt that never existed.
/// </remarks>
public class WealthHistoryService(ICashTransactionReader cash, IBondTransactionReader bonds,
    IInvestmentTransactionRepository investments, IDividendPaymentRepository dividends) : IWealthHistoryService
{
    public async Task<WealthHistory> GetWealthHistory(int userId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);

        var hasHadPositive = false;
        var hasHadNegative = false;
        foreach (var currency in (await cash.GetDailyChanges(userId, DateTime.UtcNow, cancellationToken)).GroupBy(change => change.PartitionId))
        {
            var balance = 0m;
            foreach (var change in currency.OrderBy(change => change.Day))
            {
                balance += change.ValueChange;
                hasHadPositive |= balance > 0m;
                hasHadNegative |= balance < 0m;
            }
        }

        // The probes share a scoped DbContext, so they run one after another and stop at the first hit.
        var hasHadAssets = hasHadPositive
            || await bonds.HasAnyEntries(userId, cancellationToken)
            || await investments.HasAnyByUser(userId, cancellationToken)
            || await dividends.HasPayments(userId, cancellationToken);
        return new(hasHadAssets, hasHadNegative);
    }
}