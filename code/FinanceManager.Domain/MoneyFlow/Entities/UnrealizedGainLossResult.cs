namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <param name="ExcludedInstrumentsCount">Holdings left out of the totals because a value or purchase cost could not be converted.</param>
/// <param name="UnpricedInstrumentsCount">Holdings without a market quote that are valued at their remaining purchase cost (excluded ones are not counted).</param>
public record UnrealizedGainLossResult(
    string GroupName,
    decimal CostBasis,
    decimal CurrentValue,
    decimal UnrealizedGainLoss,
    decimal UnrealizedGainLossPercent,
    DateTime AsOfDate,
    int ExcludedInstrumentsCount,
    int UnpricedInstrumentsCount = 0)
{
    public string? MissingBondNames { get; init; }
}