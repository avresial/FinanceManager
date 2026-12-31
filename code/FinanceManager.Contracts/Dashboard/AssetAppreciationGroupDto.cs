namespace FinanceManager.Contracts.Dashboard;

public sealed record AssetAppreciationGroupDto(string? Currency, decimal CapitalValue, decimal CurrentValue,
    int ValuedPositions, int UnavailablePositions, int UnpricedPositions)
{
    public string? MissingBondNames { get; init; }
}