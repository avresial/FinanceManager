namespace FinanceManager.Domain.Transactions.Bonds.Exceptions;

/// <summary>Thrown when a transaction names a bond that does not exist, for example because it was deleted a moment ago. Nothing was saved.</summary>
public class UnknownBondException(Exception? innerException = null) : InvalidOperationException(Reason, innerException)
{
    public const string Reason = "Unknown bond definition.";
}