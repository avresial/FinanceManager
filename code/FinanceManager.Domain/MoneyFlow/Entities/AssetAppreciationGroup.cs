namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <summary>Appreciation of the valued positions in one currency. A null currency identifies positions whose denomination is unavailable.</summary>
public sealed record AssetAppreciationGroup(string? Currency, decimal CapitalValue, decimal CurrentValue,
    int ValuedPositions, int UnavailablePositions, int UnpricedPositions)
{
    public string? MissingBondNames { get; init; }
}