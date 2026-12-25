namespace FinanceManager.Domain.Transactions.Bonds.Exceptions;

/// <summary>
/// Thrown when a change would leave a bond, or the people who hold it, without a value, or collides with another change to the
/// bond. Nothing was saved. The message is the reason, written for the person who asked; the API sends it with a 409.
/// </summary>
public class BondChangeRefusedException(string reason, Exception? innerException = null) : InvalidOperationException(reason, innerException)
{
    public const string HasTransactions = "This bond has transactions, so it can't be deleted.";
}