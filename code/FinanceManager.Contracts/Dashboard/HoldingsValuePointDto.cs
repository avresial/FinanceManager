namespace FinanceManager.Contracts.Dashboard;

/// <summary>One day of the holdings value chart. Capital and benchmark are null before their series start. Value is null when no held bond could be priced.</summary>
public sealed record HoldingsValuePointDto(DateTime Date, decimal? Value, decimal? Capital, decimal? Benchmark);