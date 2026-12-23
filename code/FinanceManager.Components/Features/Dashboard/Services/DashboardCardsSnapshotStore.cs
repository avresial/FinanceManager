using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Insights.Entities;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Dashboard.Services;

/// <summary>
/// Runs the stale-while-revalidate workflow for the dashboard cards that own their own request —
/// Financial insights, Subscriptions and Transaction log: paints the stored render model,
/// always re-fetches, and re-persists only when the rendered content changed. Owns the snapshot key
/// shapes so each card scopes them identically. Each card keeps its own existing API call.
/// </summary>
/// <remarks>
/// The workflow itself lives in <see cref="ISnapshotRefreshCoordinator"/> — see docs/architecture/concepts/ui-snapshots.md.
/// Every card here fetches from a client that throws on a failed request, which is what lets the
/// coordinator tell "the request failed, keep showing the snapshot" apart from "the user genuinely
/// has nothing", the latter clearing the card and overwriting storage.
/// </remarks>
public sealed class DashboardCardsSnapshotStore(ISnapshotRefreshCoordinator coordinator)
{
    /// <summary>Stale-while-revalidate for the Financial insights carousel, scoped to user + requested count.</summary>
    /// <param name="userId">Owner of the data; scopes the snapshot key.</param>
    /// <param name="count">How many insights the carousel asked for; scopes the snapshot key.</param>
    /// <param name="gate">Race protection shared with the card's other reloads.</param>
    /// <param name="claimedVersion">
    /// The version the caller already claimed from <paramref name="gate"/> before this call. Forwarded to the
    /// coordinator so it reuses that version instead of claiming a newer one — otherwise the caller's own
    /// post-run <c>IsCurrent</c> guard (which uses the pre-claimed version) would never match. Pass <c>null</c>
    /// only when the caller has not pre-claimed.
    /// </param>
    /// <param name="fetchAsync">Loads the insights fresh from the API. Returns an empty list when there is nothing to render.</param>
    /// <param name="onSnapshotPainted">Renders the stored insights before the fresh request completes.</param>
    /// <param name="onSnapshotMissing">Runs instead of <paramref name="onSnapshotPainted"/> when no usable snapshot exists.</param>
    /// <param name="onRefreshed">Renders the fresh insights; only invoked when they differ from what was painted.</param>
    public Task<SnapshotRefreshResult<List<FinancialInsight>>> RefreshInsightsAsync(
        int userId,
        int count,
        RefreshVersionGate gate,
        int? claimedVersion,
        Func<Task<List<FinancialInsight>?>> fetchAsync,
        Func<List<FinancialInsight>, Task>? onSnapshotPainted = null,
        Func<Task>? onSnapshotMissing = null,
        Func<List<FinancialInsight>, Task>? onRefreshed = null) =>
        coordinator.RunAsync(new SnapshotRefreshRequest<FinancialInsightsSnapshot, List<FinancialInsight>>
        {
            Key = BuildInsightsKey(userId, count),
            Gate = gate,
            ClaimedVersion = claimedVersion,

            // A snapshot stored for a different user or count is unusable; rejecting it falls back to a plain load.
            ToModel = snapshot => snapshot.UserId == userId
                && snapshot.Count == count
                ? snapshot.Insights
                : null,
            FetchAsync = fetchAsync,
            ToSnapshot = model => new FinancialInsightsSnapshot
            {
                UserId = userId,
                Count = count,
                Insights = model
            },
            OnSnapshotPainted = onSnapshotPainted,
            OnSnapshotMissing = onSnapshotMissing,
            OnRefreshed = onRefreshed
        });

    /// <summary>Stale-while-revalidate for the Subscriptions card, scoped to user + preferred currency.</summary>
    /// <param name="userId">Owner of the data; scopes the snapshot key.</param>
    /// <param name="currency">Preferred currency short name; scopes the snapshot key.</param>
    /// <param name="gate">Race protection shared with the card's other reloads.</param>
    /// <param name="claimedVersion">
    /// The version the caller already claimed from <paramref name="gate"/> before this call. See
    /// <see cref="RefreshInsightsAsync"/> for why it has to be forwarded.
    /// </param>
    /// <param name="fetchAsync">Loads the active subscriptions fresh from the API. Returns an empty list when there is nothing to render.</param>
    /// <param name="onSnapshotPainted">Renders the stored list before the fresh request completes.</param>
    /// <param name="onSnapshotMissing">Runs instead of <paramref name="onSnapshotPainted"/> when no usable snapshot exists.</param>
    /// <param name="onRefreshed">Renders the fresh list; only invoked when it differs from what was painted.</param>
    public Task<SnapshotRefreshResult<List<RecurringTransactionResult>>> RefreshRecurringTransactionsAsync(
        int userId,
        string currency,
        RefreshVersionGate gate,
        int? claimedVersion,
        Func<Task<List<RecurringTransactionResult>?>> fetchAsync,
        Func<List<RecurringTransactionResult>, Task>? onSnapshotPainted = null,
        Func<Task>? onSnapshotMissing = null,
        Func<List<RecurringTransactionResult>, Task>? onRefreshed = null) =>
        coordinator.RunAsync(new SnapshotRefreshRequest<RecurringTransactionsSnapshot, List<RecurringTransactionResult>>
        {
            Key = BuildRecurringTransactionsKey(userId, currency),
            Gate = gate,
            ClaimedVersion = claimedVersion,

            ToModel = snapshot => snapshot.UserId == userId && snapshot.Currency == currency
                ? snapshot.Data
                : null,
            FetchAsync = fetchAsync,
            ToSnapshot = model => new RecurringTransactionsSnapshot
            {
                UserId = userId,
                Currency = currency,
                Data = model
            },
            OnSnapshotPainted = onSnapshotPainted,
            OnSnapshotMissing = onSnapshotMissing,
            OnRefreshed = onRefreshed
        });

    /// <summary>Stale-while-revalidate for the Transaction log card, scoped to user + requested row count.</summary>
    /// <param name="userId">Owner of the data; scopes the snapshot key.</param>
    /// <param name="count">How many rows the card asked for; scopes the snapshot key.</param>
    /// <param name="gate">Race protection shared with the card's other reloads.</param>
    /// <param name="claimedVersion">
    /// The version the caller already claimed from <paramref name="gate"/> before this call. See
    /// <see cref="RefreshInsightsAsync"/> for why it has to be forwarded.
    /// </param>
    /// <param name="fetchAsync">Loads the latest transactions fresh from the API. Returns an empty page when there is nothing to render.</param>
    /// <param name="onSnapshotPainted">Renders the stored rows before the fresh request completes.</param>
    /// <param name="onSnapshotMissing">Runs instead of <paramref name="onSnapshotPainted"/> when no usable snapshot exists.</param>
    /// <param name="onRefreshed">Renders the fresh rows; only invoked when they differ from what was painted.</param>
    public Task<SnapshotRefreshResult<TransactionLogItemsPageDto>> RefreshTransactionLogAsync(
        int userId,
        int count,
        RefreshVersionGate gate,
        int? claimedVersion,
        Func<Task<TransactionLogItemsPageDto?>> fetchAsync,
        Func<TransactionLogItemsPageDto, Task>? onSnapshotPainted = null,
        Func<Task>? onSnapshotMissing = null,
        Func<TransactionLogItemsPageDto, Task>? onRefreshed = null) =>
        coordinator.RunAsync(new SnapshotRefreshRequest<TransactionLogSnapshot, TransactionLogItemsPageDto>
        {
            Key = BuildTransactionLogKey(userId, count),
            Gate = gate,
            ClaimedVersion = claimedVersion,

            ToModel = snapshot => snapshot.UserId == userId && snapshot.Count == count
                ? snapshot.Page
                : null,
            FetchAsync = fetchAsync,
            ToSnapshot = model => new TransactionLogSnapshot
            {
                UserId = userId,
                Count = count,
                Page = model
            },
            OnSnapshotPainted = onSnapshotPainted,
            OnSnapshotMissing = onSnapshotMissing,
            OnRefreshed = onRefreshed
        });

    // Per-user keys with no date component, so a single snapshot per card is overwritten on each save.
    // The count is part of the key because it changes what the card renders; v2 retires snapshots keyed per account.
    private static string BuildInsightsKey(int userId, int count) =>
        $"financial-insights:v2:{userId}:{count}";

    // v4 retires subscriptions saved before amounts were converted and carried their own currency.
    private static string BuildRecurringTransactionsKey(int userId, string currency) =>
        $"recurring-transactions:v4:{userId}:{currency}";

    // v3 retires the compact rows stored before the card showed the Transactions page's rows.
    private static string BuildTransactionLogKey(int userId, int count) => $"transaction-log:v3:{userId}:{count}";
}