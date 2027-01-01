namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>The net change of one partition of an owner's ledger on one UTC day.</summary>
public sealed record OwnerDailyChange(int PartitionId, DateTime Day, decimal ValueChange);