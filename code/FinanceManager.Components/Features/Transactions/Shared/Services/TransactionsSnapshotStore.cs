using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Shared.Services;

/// <summary>
/// Runs the stale-while-revalidate workflow for the first page of the Transactions page: paints the stored page,
/// always re-fetches, and re-persists only when the rendered page changed. Owns the key shape and the filter scope,
/// and refuses to paint a page saved before the user's own latest change.
/// </summary>
/// <remarks>
/// The workflow itself lives in <see cref="ISnapshotRefreshCoordinator"/> — see docs/architecture/concepts/ui-snapshots.md.
/// Only the first page is stored; pages added with Load more are never painted from storage.
/// </remarks>
public sealed class TransactionsSnapshotStore(ISnapshotRefreshCoordinator coordinator, TransactionDataSynchronizationService synchronization)
{
    /// <summary>Stale-while-revalidate for the first feed page, scoped to user + filter scope.</summary>
    /// <param name="userId">Owner of the data; scopes the snapshot key.</param>
    /// <param name="scope">The active filters, from <see cref="BuildScope"/>; a snapshot of another scope is not painted.</param>
    /// <param name="gate">Race protection shared with the page's other loads.</param>
    /// <param name="claimedVersion">The version the page already claimed from <paramref name="gate"/> for this load.</param>
    /// <param name="fetchAsync">Loads the first page fresh. Throws on failure; returns <c>null</c> only when the load was superseded.</param>
    /// <param name="onSnapshotPainted">Renders the stored page before the fresh request completes.</param>
    /// <param name="onSnapshotMissing">Runs instead of <paramref name="onSnapshotPainted"/> when no usable snapshot exists.</param>
    /// <param name="onRefreshed">Renders the fresh page; only invoked when it differs from what was painted.</param>
    public Task<SnapshotRefreshResult<TransactionsFirstPageModel>> RefreshFirstPageAsync(
        int userId,
        string scope,
        RefreshVersionGate gate,
        int? claimedVersion,
        Func<Task<TransactionsFirstPageModel?>> fetchAsync,
        Func<TransactionsFirstPageModel, Task>? onSnapshotPainted = null,
        Func<Task>? onSnapshotMissing = null,
        Func<TransactionsFirstPageModel, Task>? onRefreshed = null) =>
        coordinator.RunAsync(new SnapshotRefreshRequest<TransactionsFirstPageSnapshot, TransactionsFirstPageModel>
        {
            Key = BuildKey(userId),
            Gate = gate,
            ClaimedVersion = claimedVersion,

            // Another user's or another filter's page is unusable, and so is one saved before the user's own latest
            // add, edit, delete or import: painting it would show the change undone until the refresh lands.
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope && !IsOlderThanLastChange(snapshot)
                ? new TransactionsFirstPageModel(snapshot.Page, snapshot.OwnerHasNoTransactions)
                : null,
            FetchAsync = fetchAsync,
            ToSnapshot = model => new TransactionsFirstPageSnapshot
            {
                UserId = userId,
                Scope = scope,
                Page = model.Page,
                OwnerHasNoTransactions = model.OwnerHasNoTransactions,
            },
            OnSnapshotPainted = onSnapshotPainted,
            OnSnapshotMissing = onSnapshotMissing,
            OnRefreshed = onRefreshed,
        });

    /// <summary>
    /// The filters a first page depends on. A preset range is kept by name rather than by dates, so the next visit
    /// paints it although "the last 3 months" has moved on; a custom range is kept by its days.
    /// </summary>
    public static string BuildScope(string selectedRange, DateTime? customStart, DateTime? customEnd,
        IReadOnlyList<TransactionKind> kinds, IReadOnlyList<string> currencies, string? search)
    {
        var range = selectedRange == DateRangeHelper.CustomRangeKey
            ? $"{selectedRange}:{Day(customStart)}..{Day(customEnd)}"
            : selectedRange;
        var kindList = string.Join(',', kinds.Distinct().Order());
        var currencyList = string.Join(',', currencies.Select(code => code.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal));
        // Search goes last: it is free text, so anything after "search=" belongs to it.
        return $"range={range};kinds={kindList};currencies={currencyList};search={search?.Trim()}";
    }

    private bool IsOlderThanLastChange(TransactionsFirstPageSnapshot snapshot) =>
        synchronization.LastChangedAtUtc is DateTime changedAt && snapshot.FetchedAtUtc <= changedAt;

    private static string Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    // One entry per user with no date or search component, so each save overwrites it; the scope lives in the snapshot.
    private static string BuildKey(int userId) => $"transactions-first-page:v1:{userId}";
}