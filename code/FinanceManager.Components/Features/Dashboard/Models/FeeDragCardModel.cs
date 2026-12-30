using FinanceManager.Domain.Portfolio.FeeDrag.Dtos;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>What the fund fees card renders: the funds, most expensive first, and what they add up to.</summary>
public sealed record FeeDragCardModel(decimal AnnualFee, decimal MissingAfterYears, List<FeeDragFundModel> Funds)
{
    public const decimal YearlyGrowth = 0.07m;
    public const int Years = 30;

    public static FeeDragCardModel From(FeeDragAnalysisResult analysis) => new(
        analysis.AnnualFeeCost,
        Math.Round(analysis.Holdings.Sum(MissingFrom), 2, MidpointRounding.AwayFromZero),
        [.. analysis.Holdings
            .OrderByDescending(holding => holding.ExpenseRatio.HasValue)
            .ThenByDescending(holding => holding.AnnualFeeCost)
            .ThenBy(holding => holding.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(holding => holding.ListingId)
            .Select(holding => new FeeDragFundModel(
                holding.ListingId, holding.Ticker, holding.Name, holding.ExpenseRatio, holding.AnnualFeeCost))]);

    // Today's value grown without the fee, less the same value grown with it.
    private static decimal MissingFrom(FeeDragHolding holding) => holding.ExpenseRatio is decimal ratio
        ? holding.Value * (Grown(YearlyGrowth) - Grown(YearlyGrowth - ratio))
        : 0m;

    private static decimal Grown(decimal rate) => (decimal)Math.Pow((double)Math.Max(0m, 1m + rate), Years);
}