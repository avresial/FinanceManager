namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// Which way a transaction moves, as the Transactions list filters it. Cash follows the sign of the amount and a
/// bond entry the sign of its units change; a trade counts by its cash effect, so a sale is <see cref="In"/> and a
/// purchase <see cref="Out"/>. A dividend is <see cref="In"/>. A zero cash amount or units change is neither.
/// </summary>
public enum TransactionFlow
{
    In = 0,
    Out = 1
}