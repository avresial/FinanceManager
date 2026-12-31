namespace FinanceManager.Contracts.Portfolio;

/// <summary>Unit prices, oldest first, in the display currency. Each null is a week without a usable observation.</summary>
public sealed record HoldingPricesDto(string Key, string Name, string Kind, string? Ticker, decimal Units,
    decimal? Cost, decimal? Value, decimal?[] Prices, string? Exclusion);