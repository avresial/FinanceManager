namespace FinanceManager.Domain.Portfolio.Valuation.Dtos;

/// <summary>The benchmark's daily values, or none and the reason to show the user when it cannot be calculated.</summary>
public sealed record InvestmentBenchmarkSeries(IReadOnlyDictionary<DateTime, decimal> Values, string? UnavailableReason = null)
{
    public static InvestmentBenchmarkSeries Empty { get; } = new(new Dictionary<DateTime, decimal>());

    public static InvestmentBenchmarkSeries Unavailable(string reason) => new(new Dictionary<DateTime, decimal>(), reason);
}