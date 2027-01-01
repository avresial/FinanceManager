using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>
/// Loads the daily values of the types and currencies the Transactions page filters to, and shows every state of their chart at one height.
/// </summary>
public partial class TransactionValueHero : ComponentBase, IDisposable
{
    private readonly RefreshVersionGate _gate = new();
    private Selection? _selection;
    private TransactionValueChartModel? _model;
    private bool _failed;
    // What is on screen belongs to the previous selection; it stays, dimmed, until the new values arrive.
    private bool _isStale;
    private bool _isMobile;

    [Parameter] public int UserId { get; set; }
    /// <summary>The selected types; empty for all.</summary>
    [Parameter] public IReadOnlyList<TransactionKind> Kinds { get; set; } = [];
    [Parameter] public IReadOnlyList<string> Currencies { get; set; } = [];
    [Parameter] public DateTime Start { get; set; }
    [Parameter] public DateTime End { get; set; }
    /// <summary>The preset the dates come from. The last chart of the same preset is painted even after the dates moved on, as in the list.</summary>
    [Parameter] public string? Preset { get; set; }
    [Parameter] public bool IsMobile { get; set; }
    /// <summary>Leaves out the chart of an owner who has nothing to show yet.</summary>
    [Parameter] public bool HideWhenEmpty { get; set; }
    /// <summary>The held types, once they are known, so the page can name what the chart shows.</summary>
    [Parameter] public EventCallback<IReadOnlyList<TransactionKindDto>> HeldKindsChanged { get; set; }

    [Inject] public required TransactionLogHttpClient TransactionLog { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator RefreshCoordinator { get; set; }
    [Inject] public required TransactionsSnapshotStore TransactionsSnapshots { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionSync { get; set; }

    private bool IsBlank => HideWhenEmpty && !_failed && _model is { Values.Kinds.Count: 0 };

    private string EmptyMessage => $"Nothing held in {(Currencies.Count > 0 ? string.Join(" or ", Currencies) + " in " : null)}this range.";

    protected override void OnInitialized() => TransactionSync.TransactionsChanged += OnTransactionsChanged;

    protected override Task OnParametersSetAsync()
    {
        if (_model is not null && _isMobile != IsMobile) _model = new(_model.Values, IsMobile);
        _isMobile = IsMobile;

        var filters = $"{string.Join(',', Kinds.Order())}:{string.Join(',', Currencies.Order(StringComparer.Ordinal))}";
        var selection = new Selection(UserId, filters, Start.Date, End.Date, Preset);
        if (_selection == selection) return Task.CompletedTask;

        if (_selection?.UserId != UserId) _model = null;
        _isStale = _model is not null;
        _selection = selection;
        return RefreshAsync();
    }

    private async void OnTransactionsChanged()
    {
        try { await InvokeAsync(RefreshAsync); }
        catch (Exception ex) { await DispatchExceptionAsync(ex); }
    }

    private async Task RefreshAsync()
    {
        if (_selection is not Selection selection) return;
        var version = _gate.Claim();
        var (userId, scope) = (selection.UserId, selection.Scope);
        var (kinds, currencies, start, end) = (Kinds, Currencies, Start, End);
        var started = DateTime.UtcNow;
        _failed = false;
        StateHasChanged();

        var result = await RefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TransactionDailyValuesSnapshot, TransactionDailyValuesDto>
        {
            Key = $"transactions-daily-values:v1:{userId}",
            Gate = _gate,
            ClaimedVersion = version,
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope ? snapshot.Values : null,
            // Read the change marker after the snapshot, so a change another tab records while the read is pending still rejects it.
            CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshots.GetLastChangeAsync(userId) is not DateTime changedAt
                || snapshot.FetchedAtUtc > changedAt,
            FetchAsync = async () => await TransactionLog.GetDailyValues(userId, kinds, start, end, currencies),
            ToSnapshot = values => new() { UserId = userId, Scope = scope, Values = values, FetchedAtUtc = started },
            OnSnapshotPainted = values => _model is null || _isStale ? ShowAsync(values) : Task.CompletedTask,
            OnRefreshed = ShowAsync,
        });
        if (!_gate.IsCurrent(version)) return;

        _failed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        // Equal to the painted snapshot, so the coordinator did not hand it over, but not yet to what was kept on screen.
        if (!_failed && _isStale && result.Model is TransactionDailyValuesDto fresh) await ShowAsync(fresh);
        if (_isStale)
        {
            _model = null;
            _isStale = false;
        }
        StateHasChanged();
    }

    private async Task ShowAsync(TransactionDailyValuesDto values)
    {
        _model = new(values, IsMobile);
        _isStale = false;
        StateHasChanged();
        await HeldKindsChanged.InvokeAsync(values.Kinds);
    }

    public void Dispose()
    {
        _selection = null;
        _gate.Claim();
        TransactionSync.TransactionsChanged -= OnTransactionsChanged;
    }

    private sealed record Selection(int UserId, string Filters, DateTime Start, DateTime End, string? Preset)
    {
        public string Scope => $"{Filters}:{Preset ?? FormattableString.Invariant($"{Start:yyyy-MM-dd}:{End:yyyy-MM-dd}")}";
    }
}