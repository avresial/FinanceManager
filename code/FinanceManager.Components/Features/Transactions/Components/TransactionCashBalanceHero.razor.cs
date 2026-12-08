using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Components;

public partial class TransactionCashBalanceHero : ComponentBase, IAsyncDisposable
{
    private readonly RefreshVersionGate _gate = new();
    private (int UserId, string Scope, DateTime Start, DateTime End)? _selection;
    private TransactionCashBalanceDto? _balance;
    private bool _failed;
    private bool _hadSeries;

    [Parameter] public int UserId { get; set; }
    [Parameter] public DateTime Start { get; set; }
    [Parameter] public DateTime End { get; set; }
    [Parameter] public IReadOnlyList<string> Currencies { get; set; } = [];
    [Parameter] public bool IsMobile { get; set; }

    [Inject] public required TransactionLogHttpClient TransactionLog { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator RefreshCoordinator { get; set; }
    [Inject] public required TransactionsSnapshotStore TransactionsSnapshots { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionSync { get; set; }

    protected override void OnInitialized() => TransactionSync.TransactionsChanged += OnTransactionsChanged;

    protected override Task OnParametersSetAsync()
    {
        var scope = FormattableString.Invariant($"{Start:yyyy-MM-dd}:{End:yyyy-MM-dd}:{string.Join(',', Currencies.Order(StringComparer.Ordinal))}");
        var selection = (UserId, scope, Start, End);
        if (_selection == selection) return Task.CompletedTask;
        if (_selection is not (var owner, var previousScope, _, _) || owner != UserId || previousScope != scope)
            _balance = null;

        if (_selection is (var previousOwner, _, _, _) && previousOwner != UserId) _hadSeries = false;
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
        if (_selection is not (var userId, var scope, var start, var end)) return;
        var version = _gate.Claim();
        var currencies = Currencies;
        var started = DateTime.UtcNow;
        _failed = false;
        StateHasChanged();

        var result = await RefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TransactionCashBalanceSnapshot, TransactionCashBalanceDto>
        {
            Key = $"transactions-cash-balance:v1:{userId}",
            Gate = _gate,
            ClaimedVersion = version,
            ToModel = snapshot =>
            {
                if (snapshot.UserId != userId) return null;
                if (_balance is null && snapshot.Balance.Series.Count > 0)
                    _hadSeries = true;

                return snapshot.Scope == scope ? snapshot.Balance : null;
            },
            // Read the change marker after the snapshot, so a change another tab records while the read is pending still rejects it.
            CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshots.GetLastChangeAsync(userId) is not DateTime changedAt
                || snapshot.FetchedAtUtc > changedAt,
            OnSnapshotMissing = () =>
            {
                if (_balance is null && currencies.Count == 0 && _hadSeries)
                    StateHasChanged();
                return Task.CompletedTask;
            },
            FetchAsync = async () => await TransactionLog.GetCashBalance(userId, start, end, currencies),
            ToSnapshot = balance => new() { UserId = userId, Scope = scope, Balance = balance, FetchedAtUtc = started },
            OnSnapshotPainted = balance => _balance is null ? Show(balance) : Task.CompletedTask,
            OnRefreshed = Show,
        });
        if (!_gate.IsCurrent(version)) return;

        _failed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        if (!_failed && result.Model is TransactionCashBalanceDto fresh)
            SetBalance(fresh);
        StateHasChanged();
    }

    private Task Show(TransactionCashBalanceDto balance)
    {
        SetBalance(balance);
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void SetBalance(TransactionCashBalanceDto balance)
    {
        _balance = balance;
        _hadSeries = balance.Series.Count > 0;
    }

    public ValueTask DisposeAsync()
    {
        _selection = null;
        _gate.Claim();
        TransactionSync.TransactionsChanged -= OnTransactionsChanged;
        return ValueTask.CompletedTask;
    }
}