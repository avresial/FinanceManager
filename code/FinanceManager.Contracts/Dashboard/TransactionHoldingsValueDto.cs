namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The bond or investment value hero: the positions held in the range per visible currency and, for each of those currencies, one aligned
/// value series with capital (and, for investments, the benchmark named <paramref name="BenchmarkName"/>). A currency whose positions were
/// all closed by the range end has a group without positions. A currency without anything to chart has no series.
/// </summary>
public sealed record TransactionHoldingsValueDto(List<AssetAppreciationGroupDto> Groups, List<HoldingsValueSeriesDto> Series,
    string? BenchmarkName);