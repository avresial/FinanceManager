namespace FinanceManager.Domain.Transactions.Bonds.Exceptions;

/// <summary>
/// Thrown when a change would leave a bond, or the people who hold it, without a value. The message is the reason, written
/// for the person who asked; the API sends it with a 409.
/// </summary>
public class BondChangeRefusedException(string reason) : InvalidOperationException(reason);