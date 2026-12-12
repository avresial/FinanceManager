namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The bond or investment value hero: the open positions per visible currency and, when every open position is in one
/// visible currency, one aligned value series with capital (and, for investments, the benchmark named <paramref name="BenchmarkName"/>).
/// </summary>
public sealed record TransactionHoldingsValueDto(List<AssetAppreciationGroupDto> Groups, List<HoldingsValuePointDto> Series,
    string? BenchmarkName);