namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <summary>
/// Portfolio value change decomposed into dated cash movement, known fees, currency translation,
/// and a residual investment effect for the selected range. Every total is the sum of <see cref="Rows"/>,
/// which hold each investment and bond held or traded in the range, sold ones included.
/// </summary>
public sealed record PortfolioReturnAttributionResult(
    PortfolioReturnAttributionStatus Status,
    DateTime StartDate,
    DateTime EndDate,
    List<PortfolioReturnAttributionRow> Rows)
{
    public IReadOnlyList<string> MissingBonds { get; init; } = [];

    public bool IsAvailable => Status == PortfolioReturnAttributionStatus.Available;

    public decimal? TotalChange => Total(row => row.ExternalCashMovement + row.MarketEffect + row.FeeEffect + row.FxEffect);
    public decimal? ExternalCashMovement => Total(row => row.ExternalCashMovement);
    public decimal? MarketEffect => Total(row => row.MarketEffect);
    public decimal? FeeEffect => Total(row => row.FeeEffect);
    public decimal? FxEffect => Total(row => row.FxEffect);

    public static PortfolioReturnAttributionResult InsufficientData(DateTime startDate, DateTime endDate) =>
        new(PortfolioReturnAttributionStatus.InsufficientData, startDate, endDate, []);

    public static PortfolioReturnAttributionResult Unavailable(DateTime startDate, DateTime endDate) =>
        new(PortfolioReturnAttributionStatus.Unavailable, startDate, endDate, []);

    public static PortfolioReturnAttributionResult Available(
        List<PortfolioReturnAttributionRow> rows, DateTime startDate, DateTime endDate) =>
        new(PortfolioReturnAttributionStatus.Available, startDate, endDate, rows);

    private decimal? Total(Func<PortfolioReturnAttributionRow, decimal> selector) => IsAvailable ? Rows.Sum(selector) : null;
}