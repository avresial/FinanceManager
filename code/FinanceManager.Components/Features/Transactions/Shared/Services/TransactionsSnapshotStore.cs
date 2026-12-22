using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Shared.Services;

/// <summary>
/// Runs the stale-while-revalidate workflow for the first page of the Transactions page: paints the stored page,
/// always re-fetches, and re-persists only when the rendered page changed. Owns the key shape and the filter scope.
/// </summary>
/// <remarks>
/// <para>The workflow itself lives in <see cref="ISnapshotRefreshCoordinator"/> — see docs/architecture/concepts/ui-snapshots.md.
/// Only the first page is stored; pages added while scrolling are never painted from storage.</para>
/// <para>A page whose request started before the user's own latest change can show that change undone, so it is never
/// painted. When the session publishes a change, the store deletes the stored page and records the change time in
/// browser storage. Every tab and every later session reads that time and refuses older pages, including one that a
/// request already in flight during the change saves afterwards.</para>
/// </remarks>
public sealed class TransactionsSnapshotStore(
    ISnapshotRefreshCoordinator coordinator,
    ISnapshotService snapshots,
    ILoginService loginService,
    ILogger<TransactionsSnapshotStore> logger) : ITransactionsChangedHandler
{
    private DateTime? _lastChangedAtUtc;

    /// <summary>Stale-while-revalidate for the first feed page, scoped to user + filter scope.</summary>
    /// <param name="userId">Owner of the data; scopes the snapshot key.</param>
    /// <param name="scope">The active filters, from <see cref="BuildScope"/>; a snapshot of another scope is not painted.</param>
    /// <param name="gate">Race protection shared with the page's other loads.</param>
    /// <param name="claimedVersion">The version the page already claimed from <paramref name="gate"/> for this load.</param>
    /// <param name="fetchAsync">Loads the first page fresh. Throws on failure; returns <c>null</c> only when the load was superseded.</param>
    /// <param name="onSnapshotPainted">Renders the stored page before the fresh request completes.</param>
    /// <param name="onSnapshotMissing">Runs instead of <paramref name="onSnapshotPainted"/> when no usable snapshot exists.</param>
    /// <param name="onRefreshed">Renders the fresh page; only invoked when it differs from what was painted.</param>
    public async Task<SnapshotRefreshResult<TransactionsFirstPageModel>> RefreshFirstPageAsync(
        int userId,
        string scope,
        RefreshVersionGate gate,
        int? claimedVersion,
        Func<Task<TransactionsFirstPageModel?>> fetchAsync,
        Func<TransactionsFirstPageModel, Task>? onSnapshotPainted = null,
        Func<Task>? onSnapshotMissing = null,
        Func<TransactionsFirstPageModel, Task>? onRefreshed = null)
    {
        // The stored page shows the data as of the request's start, not of its save: a change published while the
        // request was out may be missing from it.
        var startedAtUtc = DateTime.UtcNow;
        var changedAtUtc = await GetLastChangeAsync(userId);
        return await coordinator.RunAsync(new SnapshotRefreshRequest<TransactionsFirstPageSnapshot, TransactionsFirstPageModel>
        {
            Key = BuildKey(userId),
            Gate = gate,
            ClaimedVersion = claimedVersion,

            // Another user's or another filter's page is unusable, and so is one saved before the user's own latest
            // add, edit, delete or import: painting it would show the change undone until the refresh lands.
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope
                && !(changedAtUtc is DateTime changedAt && snapshot.FetchedAtUtc <= changedAt)
                ? new TransactionsFirstPageModel(snapshot.Page, snapshot.OwnerHasNoTransactions)
                : null,
            FetchAsync = fetchAsync,
            ToSnapshot = model => new TransactionsFirstPageSnapshot
            {
                UserId = userId,
                Scope = scope,
                Page = model.Page,
                OwnerHasNoTransactions = model.OwnerHasNoTransactions,
                FetchedAtUtc = startedAtUtc,
            },
            OnSnapshotPainted = onSnapshotPainted,
            OnSnapshotMissing = onSnapshotMissing,
            OnRefreshed = onRefreshed,
        });
    }

    /// <summary>Records the change and forgets the stored page once the session has published a change.</summary>
    public async Task OnTransactionsChangedAsync()
    {
        // Set before the first await, so a reload started by the same change already refuses the old page.
        var changedAtUtc = DateTime.UtcNow;
        _lastChangedAtUtc = changedAtUtc;
        try
        {
            if (await loginService.GetLoggedUser() is not UserSession user) return;
            await snapshots.SetAsync(BuildChangeKey(user.UserId), new TransactionsChangeMarker { ChangedAtUtc = changedAtUtc });
            await snapshots.RemoveAsync(BuildKey(user.UserId));
        }
        catch (Exception ex)
        {
            // This session still refuses the old page by its timestamp; only another tab or a later session could paint it once.
            logger.LogWarning(ex, "Failed to record a Transactions change in browser storage.");
        }
    }

    /// <summary>
    /// When the user's transactions last changed, by this session or by another tab or session; null when no change is recorded.
    /// Any stored view of the transactions whose request started at or before it may show that change undone.
    /// </summary>
    public async Task<DateTime?> GetLastChangeAsync(int userId) => Latest(_lastChangedAtUtc, await ReadLastChangeAsync(userId));

    // Written by whichever tab or session published the change; unreadable storage leaves only this session's own time.
    private async Task<DateTime?> ReadLastChangeAsync(int userId)
    {
        try
        {
            return (await snapshots.GetAsync<TransactionsChangeMarker>(BuildChangeKey(userId)))?.ChangedAtUtc;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read the last Transactions change from browser storage.");
            return null;
        }
    }

    private static DateTime? Latest(DateTime? first, DateTime? second) =>
        first is DateTime a && second is DateTime b ? (a > b ? a : b) : first ?? second;

    /// <summary>
    /// The filters a first page depends on. A preset range is kept by name rather than by dates, so the next visit
    /// paints it although "the last 3 months" has moved on; a custom range is kept by its days.
    /// </summary>
    public static string BuildScope(string selectedRange, DateTime? customStart, DateTime? customEnd,
        IReadOnlyList<TransactionKind> kinds, IReadOnlyList<string> currencies, string? search,
        TransactionFlow? direction = null, IReadOnlyList<string>? labels = null)
    {
        var range = selectedRange == DateRangeHelper.CustomRangeKey
            ? $"{selectedRange}:{Day(customStart)}..{Day(customEnd)}"
            : selectedRange;
        var kindList = string.Join(',', kinds.Distinct().Order());
        var currencyList = string.Join(',', currencies.Select(code => code.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal));
        var directionSegment = direction is TransactionFlow flow && Enum.IsDefined(flow) ? $"direction={flow};" : string.Empty;
        var labelList = labels is { Count: > 0 }
            ? string.Join(',', labels
                .Select(name => name.Trim().ToUpperInvariant())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(Uri.EscapeDataString))
            : string.Empty;
        var labelsSegment = labelList.Length > 0 ? $"labels={labelList};" : string.Empty;
        // Search goes last: it is free text, so anything after "search=" belongs to it.
        // Omitting direction for All and labels when empty keeps existing stored scopes valid without bumping the key version.
        return $"range={range};kinds={kindList};currencies={currencyList};{directionSegment}{labelsSegment}search={search?.Trim()}";
    }

    private static string Day(DateTime? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    // One entry per user with no date or search component, so each save overwrites it; the scope lives in the snapshot.
    private static string BuildKey(int userId) => $"transactions-first-page:v1:{userId}";

    private static string BuildChangeKey(int userId) => $"transactions-changed-at:v1:{userId}";
}