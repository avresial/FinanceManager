namespace FinanceManager.Contracts.Transactions.Investments;

/// <summary>What a holding's value is based on.</summary>
public enum InvestmentHoldingValueBasis
{
    /// <summary>The market quote on the valuation date.</summary>
    Market,

    /// <summary>No market quote yet: the remaining purchase cost.</summary>
    PurchaseCost,

    /// <summary>The quote or purchase cost could not be converted: open units times the last trade price.</summary>
    LastTradePrice,
}