namespace FinanceManager.Contracts.Dashboard;

/// <summary>A bond (by name) or investment (by ticker) that could not be valued.</summary>
public sealed record TransactionMissingHoldingDto(TransactionKindDto Kind, string Name);