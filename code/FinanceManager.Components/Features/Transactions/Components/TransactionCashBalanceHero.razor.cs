using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Components.Features.Transactions.Components;

public partial class TransactionCashBalanceHero : ComponentBase, IAsyncDisposable
{
    private readonly RefreshVersionGate _gate = new();
    private readonly RefreshVersionGate _seriesGate = new();
    private readonly Dictionary<string, ElementReference> _tabs = new(StringComparer.Ordinal);
    private readonly string _chartId = $"fm-cash-series-{Guid.NewGuid():N}";
    private string? _selectedCurrency;
    private (string Currency, Task Pending)? _seriesRequest;
    private IReadOnlyList<CashBalancePointDto> _series = [];
    private bool _seriesFailed;
    private (int UserId, string Scope, DateTime Start, DateTime End)? _selection;
    private TransactionCashBalanceDto? _balance;
    private bool _failed;
    private bool _hadSeries;
    // What is on screen belongs to the previous range or currencies; it stays, dimmed, until the new values arrive.
    private bool _isStale;
    private bool _seriesStale;

    [Parameter] public int UserId { get; set; }
    [Parameter] public DateTime Start { get; set; }
    [Parameter] public DateTime End { get; set; }
    [Parameter] public bool IsMobile { get; set; }
    /// <summary>Keep room for the chart while the first values load, so opening this section on a filter change does not make the page jump.</summary>
    [Parameter] public bool ReserveChart { get; set; }
    [Parameter] public IReadOnlyList<string> Currencies { get; set; } = [];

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
        if (_selection is (_, var previousScope, _, _) && previousScope != scope)
        {
            _isStale = _balance is not null;
            _seriesStale = _series.Count > 0;
        }

        if (_selection is (var previousOwner, _, _, _) && previousOwner != UserId)
        {
            _balance = null;
            _series = [];
            _isStale = _seriesStale = _hadSeries = false;
            _selectedCurrency = null;
        }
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
        _seriesGate.Claim();
        _seriesRequest = null;
        _seriesFailed = false;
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
            OnSnapshotPainted = balance => _balance is null || _isStale ? PaintBalance(balance) : Task.CompletedTask,
            OnRefreshed = PaintBalance,
        });
        if (!_gate.IsCurrent(version)) return;

        _failed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        if (!_failed && result.Model is TransactionCashBalanceDto fresh)
            SetBalance(fresh);
        if (_isStale)
        {
            _balance = null;
            _series = [];
            _isStale = _seriesStale = false;
        }
        StateHasChanged();
        await EnsureSeriesAsync();
    }

    private Task PaintBalance(TransactionCashBalanceDto balance)
    {
        SetBalance(balance);
        _ = EnsureSeriesAsync();
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void SetBalance(TransactionCashBalanceDto balance)
    {
        _balance = balance;
        _isStale = false;
        _hadSeries = balance.Balances.Count > 0;
        var currency = balance.Balances.Any(row => row.Currency == _selectedCurrency)
            ? _selectedCurrency
            : balance.Balances.FirstOrDefault()?.Currency;
        if (_selectedCurrency != currency || balance.Balances.Count < 2)
        {
            _seriesGate.Claim();
            _seriesRequest = null;
            _series = [];
            _seriesFailed = _seriesStale = false;
        }
        _selectedCurrency = currency;
    }

    private Task EnsureSeriesAsync()
    {
        if (_balance?.Balances.Count is not > 1 || _selectedCurrency is not string currency)
            return Task.CompletedTask;

        if (_seriesRequest is (var requestedCurrency, var pending) && requestedCurrency == currency)
            return pending;

        var request = RefreshSeriesAsync(currency);
        _seriesRequest = (currency, request);
        return request;
    }

    private async Task RefreshSeriesAsync(string currency)
    {
        if (_selection is not (var userId, _, var start, var end)) return;
        var version = _seriesGate.Claim();
        var scope = FormattableString.Invariant($"{start:yyyy-MM-dd}:{end:yyyy-MM-dd}:{currency}");
        var started = DateTime.UtcNow;
        _seriesFailed = false;

        var result = await RefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TransactionCashBalanceSnapshot, TransactionCashBalanceDto>
        {
            Key = $"transactions-cash-balance-series:v1:{userId}:{currency}",
            Gate = _seriesGate,
            ClaimedVersion = version,
            ToModel = snapshot => snapshot.UserId == userId && snapshot.Scope == scope ? snapshot.Balance : null,
            CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshots.GetLastChangeAsync(userId) is not DateTime changedAt
                || snapshot.FetchedAtUtc > changedAt,
            FetchAsync = async () => await TransactionLog.GetCashBalance(userId, start, end, [currency]),
            ToSnapshot = balance => new() { UserId = userId, Scope = scope, Balance = balance, FetchedAtUtc = started },
            OnSnapshotPainted = value => _series.Count == 0 || _seriesStale ? PaintSeries(value) : Task.CompletedTask,
            OnRefreshed = PaintSeries
        });

        if (!_seriesGate.IsCurrent(version)) return;
        _seriesFailed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        // The totals above are fresh by now, so an older chart must not stay beside them.
        IReadOnlyList<CashBalancePointDto> current = _seriesFailed ? [] : result.Model?.Series ?? _series;
        if (!_series.SequenceEqual(current)) _series = current;
        _seriesStale = false;
        StateHasChanged();
    }

    private Task PaintSeries(TransactionCashBalanceDto balance)
    {
        if (_seriesStale || !_series.SequenceEqual(balance.Series))
        {
            _series = balance.Series;
            _seriesStale = false;
            StateHasChanged();
        }
        return Task.CompletedTask;
    }

    private Task SelectCurrencyAsync(string currency)
    {
        if (_selectedCurrency == currency) return Task.CompletedTask;

        _selectedCurrency = currency;
        _series = [];
        _seriesFailed = _seriesStale = false;
        return EnsureSeriesAsync();
    }

    private Task RetrySeriesAsync()
    {
        _seriesRequest = null;
        return EnsureSeriesAsync();
    }

    private async Task OnTabKeyDownAsync(KeyboardEventArgs args)
    {
        if (_balance is null || args.Key is not ("ArrowLeft" or "ArrowRight")) return;
        var rows = _balance.Balances;
        var index = rows.FindIndex(row => row.Currency == _selectedCurrency);
        var step = args.Key == "ArrowLeft" ? -1 : 1;
        var currency = rows[(index + rows.Count + step) % rows.Count].Currency;
        if (_tabs.TryGetValue(currency, out var tab)) await tab.FocusAsync();
        await SelectCurrencyAsync(currency);
    }

    public ValueTask DisposeAsync()
    {
        _selection = null;
        _gate.Claim();
        _seriesGate.Claim();
        TransactionSync.TransactionsChanged -= OnTransactionsChanged;
        return ValueTask.CompletedTask;
    }
}