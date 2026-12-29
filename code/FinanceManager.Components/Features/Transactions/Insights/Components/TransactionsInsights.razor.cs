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
public partial class TransactionsInsights : ComponentBase, IAsyncDisposable
{
    private readonly string _titleId = $"fm-tx-insights-title-{Guid.NewGuid():N}";
    private readonly RefreshVersionGate _rangeChangeGate = new();
    private readonly RefreshVersionGate _topMoversGate = new();
    private readonly InsightRead _rangeChangeRead = new();
    private readonly InsightRead _topMoversRead = new();
    private (int UserId, string Scope, DateTime Start, DateTime End)? _loadedRange;
    private TopMoversMode _moversMode = TopMoversMode.All;
    private RangeChangeModel? _rangeChange;
    private bool _rangeChangeFailed;
    private int? _matchCount;
    private TransactionTopMoversDto? _topMovers;
    private bool _topMoversFailed;
    // The card still shows the previous selection; it stays, dimmed, until the new values arrive.
    private bool _rangeChangeStale;
    private bool _topMoversStale;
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

    /// <summary>The current query’s match count, or null until known or after a failed request.</summary>
    [Parameter] public EventCallback<int?> MatchCountChanged { get; set; }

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
        if (_disposed) return;

        var range = UserId is int userId && Query is TransactionLogQuery query
            ? ((int UserId, string Scope, DateTime Start, DateTime End)?)(userId, RangeChangeModel.ScopeOf(query), query.Start, query.End)
            : null;
        if (_loadedRange == range) return;

        var sameOwner = range is not null && _loadedRange?.UserId == range.Value.UserId;
        _loadedRange = range;
        var version = _rangeChangeGate.Claim();
        _topMoversGate.Claim();
        _rangeChangeRead.Cancel();
        _topMoversRead.Cancel();
        if (!sameOwner)
        {
            _rangeChange = null;
            _topMovers = null;
        }
        _rangeChangeStale = _rangeChange is not null;
        _topMoversStale = _topMovers is not null;
        _rangeChangeFailed = _topMoversFailed = false;
        _matchCount = null;
        await MatchCountChanged.InvokeAsync(null);
        if (range is not null && _rangeChangeGate.IsCurrent(version))
            await Task.WhenAll(RefreshRangeChangeAsync(), RefreshTopMoversAsync());
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _rangeChangeGate.Claim();
        _topMoversGate.Claim();
        TransactionDataSynchronizationService.TransactionsChanged -= OnTransactionsChanged;
        _rangeChangeRead.Cancel();
        _topMoversRead.Cancel();
        return ValueTask.CompletedTask;
    }

    private async void OnTransactionsChanged()
    {
        try { await InvokeAsync(() => Task.WhenAll(RefreshRangeChangeAsync(), RefreshTopMoversAsync())); }
        catch (Exception ex) { await DispatchExceptionAsync(ex); }
    }

    private Task CloseAsync() => OpenChanged.InvokeAsync(false);

    private Task OnDrawerKeyDown(KeyboardEventArgs args) => Open && args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    private async Task RefreshRangeChangeAsync()
    {
        if (_disposed || _loadedRange is not (int userId, string scope, DateTime start, DateTime end) || Query is not TransactionLogQuery query) return;
        // The coordinator awaits its snapshot write after OnRefreshed, so a newer refresh can start and fail meanwhile; the
        // version claimed here lets this run see that once RunAsync returns and leave the newer run's Retry alone.
        var version = _rangeChangeGate.Claim();
        _rangeChangeRead.Cancel();
        _rangeChangeFailed = false;

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<RangeChangeSnapshot, RangeChangeModel>
        {
            // v2 retires v1 snapshots saved before RangeChangeLine carried UnpricedCount and before ScopeOf used the query JSON shape.
            Key = $"transactions-range-change:v2:{userId}",
            Gate = _rangeChangeGate,
            ClaimedVersion = version,
            // One stored entry per owner; a snapshot of another selection would show the wrong totals, so it is not painted.
            ToModel = snapshot => (_rangeChange is null || _rangeChangeStale) && snapshot.UserId == userId && snapshot.Scope == scope
                ? new RangeChangeModel(snapshot.Scope, snapshot.Lines)
                : null,
            FetchAsync = () => _rangeChangeRead.RunAsync<RangeChangeModel>(_rangeChangeGate, version, async token =>
            {
                var lines = await TransactionLogHttpClient.GetRangeChange(userId, query, token)
                    ?? throw new System.Text.Json.JsonException("The range change response body was null.");
                return new RangeChangeModel(scope, [.. lines.Select(line => new RangeChangeLine((TransactionKind)line.Kind, line.Currency, line.Net, line.Count, line.UnpricedCount))]);
            }),
            ToSnapshot = model => new RangeChangeSnapshot { UserId = userId, Scope = model.Scope, Lines = [.. model.Lines] },
            // A snapshot can predate the latest change, so only fresh lines give the page its match count.
            OnSnapshotPainted = ShowRangeChange,
            OnRefreshed = async model =>
            {
                await ShowRangeChange(model);
                await PublishMatchCountAsync(model.Lines.Sum(line => line.Count));
            },
        });
        if (_disposed || !_rangeChangeGate.IsCurrent(version)) return;

        _rangeChangeFailed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        if (_rangeChangeStale)
        {
            _rangeChange = null;
            _rangeChangeStale = false;
        }
        StateHasChanged();
        await PublishMatchCountAsync(_rangeChangeFailed ? null : result.Model?.Lines.Sum(line => line.Count));
    }

    private async Task RefreshTopMoversAsync()
    {
        if (_disposed || _loadedRange is not (int userId, string scope, _, _) || Query is not TransactionLogQuery query) return;
        // See RefreshRangeChangeAsync: a run that finishes its snapshot write after a newer run started must not touch its state.
        var version = _topMoversGate.Claim();
        _topMoversRead.Cancel();
        _topMoversFailed = false;
        // The stored movers show the data as of their request's start, so a change made since, in any tab, may be missing from them.
        var startedAtUtc = DateTime.UtcNow;

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TopMoversSnapshot, TransactionTopMoversDto>
        {
            // v2 stores the request start time and unpriced trade count.
            Key = $"transactions-top-movers:v2:{userId}",
            Gate = _topMoversGate,
            ClaimedVersion = version,
            ToModel = snapshot => (_topMovers is null || _topMoversStale) && snapshot.UserId == userId && snapshot.Scope == scope ? snapshot.Movers : null,
            // Read the shared marker after retrieving the snapshot to catch changes published while the snapshot was loading.
            CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshotStore.GetLastChangeAsync(userId) is not DateTime changedAt
                || snapshot.FetchedAtUtc > changedAt,
            FetchAsync = () => _topMoversRead.RunAsync(_topMoversGate, version, token => TransactionLogHttpClient.GetTopMovers(userId, query, token)),
            ToSnapshot = movers => new TopMoversSnapshot { UserId = userId, Scope = scope, Movers = movers, FetchedAtUtc = startedAtUtc },
            OnSnapshotPainted = ShowTopMovers,
            OnSnapshotMissing = () => _topMovers is null ? ShowTopMovers(null) : Task.CompletedTask,
            OnRefreshed = ShowTopMovers,
        });
        if (_disposed || !_topMoversGate.IsCurrent(version)) return;

        // With nothing on screen, a failed or bodiless response leaves the card with nothing to show but Retry.
        _topMoversFailed = result.Model is null;
        if (_topMoversStale)
        {
            _topMovers = null;
            _topMoversStale = false;
        }
        if (_topMoversFailed && _topMovers is null) Logger.LogWarning("The Transactions top movers could not be loaded ({Outcome}).", result.Outcome);
        StateHasChanged();
    }

    private Task ShowTopMovers(TransactionTopMoversDto? movers)
    {
        _topMovers = movers;
        _topMoversStale = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Task ShowRangeChange(RangeChangeModel model)
    {
        _rangeChange = model;
        _rangeChangeStale = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Task PublishMatchCountAsync(int? count)
    {
        if (_matchCount == count) return Task.CompletedTask;
        _matchCount = count;
        return MatchCountChanged.InvokeAsync(count);
    }

    private sealed class InsightRead
    {
        private CancellationTokenSource? _active;

        public void Cancel() => _active?.Cancel();

        public async Task<T?> RunAsync<T>(RefreshVersionGate gate, int version, Func<CancellationToken, Task<T?>> fetch)
            where T : class
        {
            if (!gate.IsCurrent(version)) return null;

            using var source = new CancellationTokenSource();
            _active = source;
            try
            {
                return await fetch(source.Token);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                // The caller has already advanced the gate, so the coordinator discards this result.
                return null;
            }
            finally
            {
                if (_active == source)
                    _active = null;
            }
        }
    }
}