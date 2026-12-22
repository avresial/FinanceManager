using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>Value, Asset appreciation and the value/capital/benchmark chart, one currency at a time, of the bonds or investments the Transactions page filters to.</summary>
public partial class TransactionHoldingsValueHero : ComponentBase, IAsyncDisposable
{
    private readonly RefreshVersionGate _gate = new();
    private (int UserId, TransactionKind Kind, string Scope, DateTime Start, DateTime End)? _selection;
    private TransactionHoldingsValueDto? _value;
    private readonly string _panelId = $"fm-holdings-series-{Guid.NewGuid():N}";
    private string? _selectedCurrency;
    private bool _failed;
    private bool _hadSeries;
    // What is on screen belongs to the previous range or currencies; it stays, dimmed, until the new values arrive.
    private bool _isStale;

    [Parameter] public int UserId { get; set; }
    [Parameter] public TransactionKind Kind { get; set; }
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

    private string Title => Kind == TransactionKind.Bond ? "Bonds value" : "Investments value";
    private string Noun => Kind == TransactionKind.Bond ? "bond value" : "investment value";
    private string EmptyMessage => $"No {(Kind == TransactionKind.Bond ? "bonds" : "investments")} held in {(Currencies.Count > 0 ? string.Join(" or ", Currencies) + " in " : null)}this range.";

    protected override void OnInitialized() => TransactionSync.TransactionsChanged += OnTransactionsChanged;

    protected override Task OnParametersSetAsync()
    {
        var scope = FormattableString.Invariant($"{Kind}:{Start:yyyy-MM-dd}:{End:yyyy-MM-dd}:{string.Join(',', Currencies.Order(StringComparer.Ordinal))}");
        var selection = (UserId, Kind, scope, Start, End);
        if (_selection == selection) return Task.CompletedTask;
        if (_selection is (_, _, var previousScope, _, _) && previousScope != scope)
            _isStale = _value is not null;

        if (_selection is (var previousOwner, var previousKind, _, _, _) && (previousOwner != UserId || previousKind != Kind))
        {
            _value = null;
            _isStale = _hadSeries = false;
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
        if (_selection is not (var userId, var kind, var scope, var start, var end)) return;
        var version = _gate.Claim();
        var currencies = Currencies;
        var started = DateTime.UtcNow;
        _failed = false;
        StateHasChanged();

        var result = await RefreshCoordinator.RunAsync(new SnapshotRefreshRequest<TransactionHoldingsValueSnapshot, TransactionHoldingsValueDto>
        {
            Key = $"transactions-holdings-value:v2:{userId}:{kind}",
            Gate = _gate,
            ClaimedVersion = version,
            ToModel = snapshot =>
            {
                if (snapshot.UserId != userId) return null;
                if (_value is null && snapshot.Value.Series.Count > 0)
                    _hadSeries = true;

                return snapshot.Scope == scope ? snapshot.Value : null;
            },
            // Read the change marker after the snapshot, so a change another tab records while the read is pending still rejects it.
            CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshots.GetLastChangeAsync(userId) is not DateTime changedAt
                || snapshot.FetchedAtUtc > changedAt,
            OnSnapshotMissing = () =>
            {
                if (_value is null && _hadSeries)
                    StateHasChanged();
                return Task.CompletedTask;
            },
            FetchAsync = async () => await TransactionLog.GetHoldingsValue(userId, kind, start, end, currencies),
            ToSnapshot = value => new() { UserId = userId, Scope = scope, Value = value, FetchedAtUtc = started },
            OnSnapshotPainted = value => _value is null || _isStale ? Show(value) : Task.CompletedTask,
            OnRefreshed = Show,
        });
        if (!_gate.IsCurrent(version)) return;

        _failed = result.Outcome is SnapshotRefreshOutcome.Failed or SnapshotRefreshOutcome.Empty;
        if (!_failed && result.Model is TransactionHoldingsValueDto fresh)
            SetValue(fresh);
        if (_isStale)
        {
            _value = null;
            _isStale = false;
        }
        StateHasChanged();
    }

    private Task Show(TransactionHoldingsValueDto value)
    {
        SetValue(value);
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void SetValue(TransactionHoldingsValueDto value)
    {
        _value = value;
        _isStale = false;
        _hadSeries = value.Series.Count > 0;
        var rows = value.Groups.Where(group => group.Currency is not null).ToList();
        // A currency sold out during the range is worth nothing now, so start on one that is still held.
        if (rows.All(row => row.Currency != _selectedCurrency))
            _selectedCurrency = (rows.Find(row => row.ValuedPositions > 0) ?? rows.FirstOrDefault())?.Currency;
    }

    private static string PositionCount(int count) => count == 1 ? "1 position" : $"{count} positions";

    public ValueTask DisposeAsync()
    {
        _selection = null;
        _gate.Claim();
        TransactionSync.TransactionsChanged -= OnTransactionsChanged;
        return ValueTask.CompletedTask;
    }
}