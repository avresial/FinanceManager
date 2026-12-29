namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The value chart of the holdings in one currency, never converted from another. <paramref name="BenchmarkUnavailable"/> tells the user
/// why the points have no benchmark, when it could not be calculated.
/// </summary>
public sealed record HoldingsValueSeriesDto(string Currency, List<HoldingsValuePointDto> Points, string? BenchmarkUnavailable = null)
{
    public string? MissingBondNames { get; init; }
}