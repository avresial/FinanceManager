using FinanceManager.Components.Shared.Models;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>
/// When a session last published a transaction change for the user. Kept in browser storage beside the stored
/// Transactions page, so every tab and every later session refuses a page whose request started before it.
/// </summary>
public sealed class TransactionsChangeMarker : SnapshotBase
{
    public DateTime ChangedAtUtc { get; set; }
}