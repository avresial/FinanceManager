namespace FinanceManager.Contracts.Dashboard;

/// <summary>The value chart of the holdings in one currency, never converted from another.</summary>
public sealed record HoldingsValueSeriesDto(string Currency, List<HoldingsValuePointDto> Points);