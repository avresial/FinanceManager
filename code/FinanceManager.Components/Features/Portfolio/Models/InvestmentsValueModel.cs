using FinanceManager.Components.Shared.Components.Charts;
using FinanceManager.Domain.MoneyFlow.Entities;
using System.Text.Json.Serialization;

namespace FinanceManager.Components.Features.Portfolio.Models;

/// <param name="OpenPositionCount">Holdings with non-zero signed units (oversold ones included), exactly what the Holdings card lists.</param>
/// <param name="UnpricedPositionCount">Open positions without a market quote, valued at their remaining purchase cost.</param>
/// <param name="UnconvertedPositionCount">Open positions left out of the totals because an exchange rate is missing.</param>
/// <param name="BenchmarkUnavailable">Why there is no benchmark line, when it could not be calculated.</param>
public sealed record InvestmentsValueModel(IReadOnlyList<TimeSeriesModel> Series, IReadOnlyList<TimeSeriesOverlay> Overlays,
    decimal CurrentValue, decimal CostBasis, string Currency, string BenchmarkName, int OpenPositionCount = 0, int UnpricedPositionCount = 0, int UnconvertedPositionCount = 0,
    string? BenchmarkUnavailable = null)
{
    /// <summary>Position presence, independent of pricing: false only after a full exit or before the first trade.</summary>
    [JsonIgnore]
    public bool HasOpenPositions => OpenPositionCount > 0;

    /// <summary>A positive remaining purchase cost can serve as the baseline for the gain.</summary>
    [JsonIgnore]
    public bool HasCostBasis => CostBasis > 0m;
}