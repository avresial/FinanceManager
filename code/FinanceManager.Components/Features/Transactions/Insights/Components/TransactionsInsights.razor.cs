using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Insights.Components;

/// <summary>
/// Hosts the Transactions page's insight cards and loads the Range change and Top movers for the page's active query. Each paints its
/// last snapshot for the same selection, then always refreshes (docs/architecture/concepts/ui-snapshots.md); each reloads when the selection
/// changes and after any add, edit, delete or import. Top movers snapshots must also be newer than the latest transaction change.
/// State lives here because switching between the column and the drawer renders the cards anew.
/// </summary>
public partial class TransactionsInsights : ComponentBase, IDisposable
{
    private readonly string _titleId = $"fm-tx-insights-title-{Guid.NewGuid():N}";
    private readonly RefreshVersionGate _rangeChangeGate = new();
    private readonly RefreshVersionGate _topMoversGate = new();
    private int? _loadedUserId;
    private string? _loadedScope;
    private RangeChangeModel? _rangeChange;
    private bool _rangeChangeFailed;
    private (int UserId, string Scope, DateTime Start, DateTime End)? _loadedTopMovers;
    private TransactionTopMoversDto? _topMovers;
    private bool _topMoversFailed;
    private bool _disposed;

    /// <summary>Below the desktop breakpoint the cards live in a drawer instead of a column.</summary>
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Whether the mobile drawer is open. Switching to desktop closes it.</summary>
    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>The signed-in owner; nothing loads until it is known.</summary>
    [Parameter] public int? UserId { get; set; }

    /// <summary>The same range and filter query the page sends to the feed, so new filters reach both together.</summary>
    [Parameter] public TransactionLogQuery? Query { get; set; }

    /// <summary>The selected range preset (e.g. "3M") or <c>Custom</c>, for the card titles.</summary>
    [Parameter] public string RangeLabel { get; set; } = string.Empty;

    [Inject] public required TransactionLogHttpClient TransactionLogHttpClient { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required TransactionsSnapshotStore TransactionsSnapshotStore { get; set; }
    [Inject] public required ILogger<TransactionsInsights> Logger { get; set; }

    protected override void OnInitialized() => TransactionDataSynchronizationService.TransactionsChanged += OnTransactionsChanged;

    protected override async Task OnParametersSetAsync()
    {
        // The drawer only exists below the desktop breakpoint; once the column shows the cards it must not reopen on the way back.
        if (!IsMobile && Open)
            await OpenChanged.InvokeAsync(false);

        if (UserId is not int userId || Query is not TransactionLogQuery query) return;
        var scope = RangeChangeModel.ScopeOf(query);
        var refreshes = new List<Task>(2);
        if (userId != _loadedUserId || scope != _loadedScope)
        {
            _loadedUserId = userId;
            _loadedScope = scope;
            refreshes.Add(RefreshRangeChangeAsync());
        }
        // Stored snapshots match by day so a preset ending at "now" can paint on a later visit.
        // Changes to the exact range still fetch new movers while the page is open.
        var topMovers = (userId, scope, query.Start, query.End);
        if (_loadedTopMovers != topMovers)
        {
            _loadedTopMovers = topMovers;
            _topMovers = null;
            refreshes.Add(RefreshTopMoversAsync());
        }
        await Task.WhenAll(refreshes);
    }

    public void Dispose()
    {
        _disposed = true;
        TransactionDataSynchronizationService.TransactionsChanged -= OnTransactionsChanged;
    }

    private void OnTransactionsChanged() => _ = InvokeAsync(() => Task.WhenAll(RefreshRangeChangeAsync(), RefreshTopMoversAsync()));

    private Task CloseAsync() => OpenChanged.InvokeAsync(false);

    private Task OnDrawerKeyDown(KeyboardEventArgs args) => Open && args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    private async Task RefreshRangeChangeAsync()
    {
        if (_disposed || _loadedUserId is not int userId || _loadedScope is not string scope || Query is not TransactionLogQuery query) return;
        _rangeChangeFailed = false;

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<RangeChangeSnapshot, RangeChangeModel>
        {
            // v2 retires v1 snapshots saved before RangeChangeLine carried UnpricedCount and before ScopeOf used the query JSON shape.
            Key = $"transactions-range-change:v2:{userId}",
            Gate = _rangeChangeGate,
            // One stored entry per owner; a snapshot of another selection would show the wrong totals, so it is not painted.
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope ? new RangeChangeModel(snapshot.Scope, snapshot.Lines) : null,
            FetchAsync = async () => await TransactionLogHttpClient.GetRangeChange(userId, query) is List<TransactionRangeChangeDto> lines
                ? new RangeChangeModel(scope, [.. lines.Select(line => new RangeChangeLine((TransactionKind)line.Kind, line.Currency, line.Net, line.Count, line.UnpricedCount))])
                : null,
            ToSnapshot = model => new RangeChangeSnapshot { UserId = userId, Scope = model.Scope, Lines = [.. model.Lines] },
            OnSnapshotPainted = ShowRangeChange,
            OnSnapshotMissing = () => ShowRangeChange(null),
            OnRefreshed = ShowRangeChange,
        });
        if (_disposed || result.Outcome == SnapshotRefreshOutcome.Superseded) return;

        // With nothing painted, a failed or bodiless response leaves the card with nothing to show but Retry.
        _rangeChangeFailed = result.Model is null;
        if (_rangeChangeFailed) Logger.LogWarning("The Transactions range change could not be loaded ({Outcome}).", result.Outcome);
        StateHasChanged();
    }

    private async Task RefreshTopMoversAsync()
    {
        if (_disposed || _loadedTopMovers is not (int userId, string scope, _, _) || Query is not TransactionLogQuery query) return;
        _topMoversFailed = false;
        // Claimed before the change marker is read, so a refresh started later still wins however the reads interleave.
        var version = _topMoversGate.Claim();
        // The stored movers show the data as of their request's start, so a change made since, in any tab, may be missing from them.
        var startedAtUtc = DateTime.UtcNow;
        var changedAtUtc = await TransactionsSnapshotStore.GetLastChangeAsync(userId);

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TopMoversSnapshot, TransactionTopMoversDto>
        {
            // v2 stores the request start time and unpriced trade count.
            Key = $"transactions-top-movers:v2:{userId}",
            Gate = _topMoversGate,
            ClaimedVersion = version,
            // Paint only into an empty card for the matching scope, if no transaction changed since the snapshot request started.
            ToModel = snapshot => _topMovers is null && snapshot.UserId == userId && snapshot.Scope == scope
                && !(changedAtUtc is DateTime changedAt && snapshot.FetchedAtUtc <= changedAt) ? snapshot.Movers : null,
            FetchAsync = () => TransactionLogHttpClient.GetTopMovers(userId, query),
            ToSnapshot = movers => new TopMoversSnapshot { UserId = userId, Scope = scope, Movers = movers, FetchedAtUtc = startedAtUtc },
            OnSnapshotPainted = ShowTopMovers,
            OnSnapshotMissing = () => _topMovers is null ? ShowTopMovers(null) : Task.CompletedTask,
            OnRefreshed = ShowTopMovers,
        });
        if (_disposed || result.Outcome == SnapshotRefreshOutcome.Superseded) return;

        // With nothing on screen, a failed or bodiless response leaves the card with nothing to show but Retry.
        _topMoversFailed = result.Model is null;
        if (_topMoversFailed && _topMovers is null) Logger.LogWarning("The Transactions top movers could not be loaded ({Outcome}).", result.Outcome);
        StateHasChanged();
    }

    private Task ShowTopMovers(TransactionTopMoversDto? movers)
    {
        _topMovers = movers;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Task ShowRangeChange(RangeChangeModel? model)
    {
        _rangeChange = model;
        StateHasChanged();
        return Task.CompletedTask;
    }
}