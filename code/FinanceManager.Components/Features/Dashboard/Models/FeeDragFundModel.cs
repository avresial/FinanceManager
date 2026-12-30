namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>One fund's row. A null <see cref="ExpenseRatio"/> means its fee is not known.</summary>
public sealed record FeeDragFundModel(long ListingId, string Ticker, string Name, decimal? ExpenseRatio, decimal AnnualFee, bool PriceMissing = false)
{
    public bool HasKnownCost => !PriceMissing && ExpenseRatio.HasValue;
}