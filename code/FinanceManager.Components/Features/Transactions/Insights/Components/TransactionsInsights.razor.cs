using FinanceManager.Components.Features.Dashboard.Models;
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
/// Hosts the Transactions page's insight cards and loads their data for the page's range and filters. The Range change card paints its
/// last snapshot for the same selection, then always refreshes (docs/architecture/concepts/ui-snapshots.md); it reloads when the selection
/// changes and after any add, edit, delete or import.
/// </summary>
public partial class TransactionsInsights : ComponentBase, IDisposable
{
    private readonly string _titleId = $"fm-tx-insights-title-{Guid.NewGuid():N}";
    private readonly RefreshVersionGate _rangeChangeGate = new();
    private int? _loadedUserId;
    private string? _loadedScope;
    private RangeChangeModel? _rangeChange;
    private bool _rangeChangeFailed;
    private bool _disposed;

    /// <summary>Below the desktop breakpoint the cards live in a drawer instead of a column.</summary>
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Whether the mobile drawer is open. Switching to desktop closes it.</summary>
    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>The signed-in owner; nothing loads until it is known.</summary>
    [Parameter] public int? UserId { get; set; }
    [Parameter] public DateTime RangeStart { get; set; }
    [Parameter] public DateTime RangeEnd { get; set; }

    /// <summary>The selected range preset (e.g. "3M") or <c>Custom</c>, for the card titles.</summary>
    [Parameter] public string RangeLabel { get; set; } = string.Empty;
    [Parameter] public TransactionLogFilter Filter { get; set; } = TransactionLogFilter.None;
    [Parameter] public string? Search { get; set; }

    [Inject] public required TransactionLogHttpClient TransactionLogHttpClient { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required ILogger<TransactionsInsights> Logger { get; set; }

    protected override void OnInitialized() => TransactionDataSynchronizationService.TransactionsChanged += OnTransactionsChanged;

    protected override async Task OnParametersSetAsync()
    {
        // The drawer only exists below the desktop breakpoint; once the column shows the cards it must not reopen on the way back.
        if (!IsMobile && Open)
            await OpenChanged.InvokeAsync(false);

        if (UserId is not int userId) return;
        var scope = RangeChangeModel.ScopeOf(RangeStart, RangeEnd, Filter, Search);
        if (userId == _loadedUserId && scope == _loadedScope) return;
        _loadedUserId = userId;
        _loadedScope = scope;
        await RefreshRangeChangeAsync();
    }

    public void Dispose()
    {
        _disposed = true;
        TransactionDataSynchronizationService.TransactionsChanged -= OnTransactionsChanged;
    }

    private void OnTransactionsChanged() => _ = InvokeAsync(RefreshRangeChangeAsync);

    private Task CloseAsync() => OpenChanged.InvokeAsync(false);

    private Task OnDrawerKeyDown(KeyboardEventArgs args) => Open && args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    private async Task RefreshRangeChangeAsync()
    {
        if (_disposed || _loadedUserId is not int userId || _loadedScope is not string scope) return;
        TransactionLogQuery query = new(RangeStart, RangeEnd, Kinds: Filter.Kinds, Currencies: Filter.Currencies, Search: Search);
        _rangeChangeFailed = false;

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<RangeChangeSnapshot, RangeChangeModel>
        {
            Key = $"transactions-range-change:v1:{userId}",
            Gate = _rangeChangeGate,
            // One stored entry per owner; a snapshot of another selection would show the wrong totals, so it is not painted.
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope ? new RangeChangeModel(snapshot.Scope, snapshot.Lines) : null,
            FetchAsync = async () => await TransactionLogHttpClient.GetRangeChange(userId, query) is List<TransactionRangeChangeDto> lines
                ? new RangeChangeModel(scope, [.. lines.Select(line => new RangeChangeLine((TransactionKind)line.Kind, line.Currency, line.Net, line.Count))])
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

    private Task ShowRangeChange(RangeChangeModel? model)
    {
        _rangeChange = model;
        StateHasChanged();
        return Task.CompletedTask;
    }
}