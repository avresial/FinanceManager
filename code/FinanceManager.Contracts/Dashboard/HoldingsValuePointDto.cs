namespace FinanceManager.Contracts.Dashboard;

/// <summary>One day of the holdings value chart. Capital and benchmark are null before their series start.</summary>
public sealed record HoldingsValuePointDto(DateTime Date, decimal Value, decimal? Capital, decimal? Benchmark);