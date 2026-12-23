namespace FinanceManager.Domain.Transactions.Shared.Repositories;

/// <summary>
/// The database refused a batch of new transactions and saved none of them, so the caller may safely save them again in smaller
/// parts. A failure that leaves it unclear whether the batch was saved is never reported this way.
/// </summary>
/// <param name="message">What the database reported.</param>
/// <param name="isTemporary">The cause was the connection, a timeout or a deadlock rather than one of the rows.</param>
/// <param name="innerException">The original failure.</param>
public sealed class TransactionBatchRejectedException(string message, bool isTemporary, Exception innerException)
    : Exception(message, innerException)
{
    public bool IsTemporary { get; } = isTemporary;
}