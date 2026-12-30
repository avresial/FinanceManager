namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>The running total and the entry values used to calculate it, keyed by entry ID in the reader result.</summary>
public readonly record struct OwnerRunningTotal(int PartitionId, DateTime PostingDate, decimal ValueChange, decimal Total)
{
    public bool Matches(int partitionId, DateTime postingDate, decimal valueChange) =>
        PartitionId == partitionId && PostingDate == postingDate && ValueChange == valueChange;
}