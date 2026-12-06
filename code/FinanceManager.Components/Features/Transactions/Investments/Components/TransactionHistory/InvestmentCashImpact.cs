using FinanceManager.Contracts.Transactions.Investments;

namespace FinanceManager.Components.Features.Transactions.Investments.Components.TransactionHistory;

/// <summary>
/// A trade's effect on cash in its own currency: a buy is an outflow, a sell an inflow, and the fee always reduces it.
/// The trade row and the Transactions day net both use it, so a single-trade day's net matches its row.
/// </summary>
public static class InvestmentCashImpact
{
    public static decimal Of(InvestmentTransactionDto transaction)
    {
        var gross = transaction.Quantity * transaction.UnitPrice;
        var fee = transaction.Fee ?? 0m;
        return transaction.Type == InvestmentTransactionTypeDto.Sell ? gross - fee : -(gross + fee);
    }
}