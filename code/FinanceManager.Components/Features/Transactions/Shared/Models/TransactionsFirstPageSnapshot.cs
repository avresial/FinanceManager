using FinanceManager.Components.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>
/// Last-rendered first page of the Transactions page. The owner and the filter scope are stored alongside the
/// content, so a snapshot saved for another user or another range, kind, currency, direction, label or search is rejected instead of painted.
/// </summary>
public sealed class TransactionsFirstPageSnapshot : SnapshotBase
{
    public int UserId { get; set; }

    /// <summary>The filters that produced the page; see <c>TransactionsSnapshotStore.BuildScope</c>.</summary>
    public string Scope { get; set; } = string.Empty;

    public TransactionLogItemsPageDto Page { get; set; } = new([], null);

    public bool OwnerHasNoTransactions { get; set; }
}