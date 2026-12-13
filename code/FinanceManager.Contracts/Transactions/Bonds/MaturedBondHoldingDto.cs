namespace FinanceManager.Contracts.Transactions.Bonds;

public sealed record MaturedBondHoldingDto(int BondDetailsId, string Name, decimal Units, DateOnly MaturityDate);