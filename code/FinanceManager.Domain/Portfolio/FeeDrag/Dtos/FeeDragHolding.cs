namespace FinanceManager.Domain.Portfolio.FeeDrag.Dtos;

/// <summary>
/// ETF holding. A null value means no usable price was available.
/// </summary>
public sealed class FeeDragHolding
{
    public long ListingId { get; set; }
    public string Ticker { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal? Value { get; set; }
    public decimal? ExpenseRatio { get; set; }
    public decimal AnnualFeeCost { get; set; }
}