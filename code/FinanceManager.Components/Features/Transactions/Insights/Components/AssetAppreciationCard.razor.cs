using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Insights.Components;

public partial class AssetAppreciationCard : ComponentBase, IDisposable
{
    private readonly RefreshVersionGate _gate = new();
    // The scope matches snapshots to the day; the exact end also reloads a same-day later end, such as a re-selected preset.
    private (int UserId, TransactionKind Kind, string Scope, DateTime End)? _loaded;
    private List<AssetAppreciationGroupDto>? _groups;
    private bool _failed;
    // The groups on screen belong to the previous selection; they stay, dimmed, until the new ones arrive.
    private bool _isStale;
    private bool _disposed;

    [Parameter] public int UserId { get; set; }
    [Parameter] public TransactionKind Kind { get; set; }
    [Parameter] public DateTime End { get; set; }
    [Parameter] public IReadOnlyList<string>? Currencies { get; set; }
    [Inject] public required AssetsHttpClient AssetsHttpClient { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }

    protected override void OnInitialized() => TransactionDataSynchronizationService.TransactionsChanged += OnTransactionsChanged;

    protected override Task OnParametersSetAsync()
    {
        var scope = RangeChangeModel.ScopeOf(new TransactionLogQuery(End, End, Kinds: [Kind], Currencies: Currencies));
        if (_loaded == (UserId, Kind, scope, End)) return Task.CompletedTask;
        // A later end on the same day keeps the painted values as they are; other currencies or days dim them until theirs arrive.
        if (_loaded is not (var userId, var loadedKind, var loadedScope, _) || userId != UserId || loadedKind != Kind)
        {
            _groups = null;
            _isStale = false;
        }
        else if (loadedScope != scope)
        {
            _isStale = _groups is not null;
        }
        _loaded = (UserId, Kind, scope, End);
        return RefreshAsync();
    }

    public void Dispose()
    {
        _disposed = true;
        _gate.Claim();
        TransactionDataSynchronizationService.TransactionsChanged -= OnTransactionsChanged;
    }

    private async void OnTransactionsChanged()
    {
        try { await InvokeAsync(RefreshAsync); }
        catch (Exception ex) { await DispatchExceptionAsync(ex); }
    }

    private async Task RefreshAsync()
    {
        if (_disposed || _loaded is not (int userId, _, string scope, _)) return;
        var kind = Kind;
        var end = End;
        var currencies = Currencies;
        var version = _gate.Claim();
        _failed = false;
        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<AssetAppreciationSnapshot, List<AssetAppreciationGroupDto>>
        {
            Key = $"transactions-asset-appreciation:v1:{userId}:{kind}",
            Gate = _gate,
            ClaimedVersion = version,
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope ? snapshot.Groups : null,
            FetchAsync = () => AssetsHttpClient.GetAssetAppreciationAsync(userId, kind, end, currencies),
            ToSnapshot = groups => new AssetAppreciationSnapshot { UserId = userId, Scope = scope, Groups = groups },
            // Unless they are stale, groups on screen belong to this user and scope, so a stored snapshot only paints an empty
            // or stale card: an older entry left by a failed write must not replace newer values while refreshing.
            OnSnapshotPainted = groups => _groups is null || _isStale ? Show(groups) : Task.CompletedTask,
            // Nothing to clear here: OnParametersSetAsync already marked the groups of another scope stale, and a same-day later end
            // keeps its values painted even when the earlier snapshot was never stored.
            OnSnapshotMissing = () => Task.CompletedTask,
            OnRefreshed = Show,
        });
        if (!_gate.IsCurrent(version)) return;

        _failed = result.Model is null;
        if (_isStale)
        {
            _groups = null;
            _isStale = false;
        }
        StateHasChanged();
    }

    private Task Show(List<AssetAppreciationGroupDto>? groups)
    {
        _groups = groups;
        _isStale = false;
        StateHasChanged();
        return Task.CompletedTask;
    }
}