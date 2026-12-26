using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class RecurringTransactionDetectorCard : IDisposable
{
    private bool _isLoading;
    private bool _hasError;
    private Currency _currency = DefaultCurrency.PLN;
    private List<RecurringTransactionResult> _subscriptions = [];
    private readonly RefreshVersionGate _refreshGate = new();
    private readonly CancellationTokenSource _disposed = new();

    [Parameter] public string Height { get; set; } = "300px";

    [Inject] public required ILogger<RecurringTransactionDetectorCard> Logger { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required RecurringTransactionDetectorHttpClient RecurringTransactionDetectorHttpClient { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required DashboardCardsSnapshotStore SnapshotStore { get; set; }

    // Read on every render, so a dashboard left open past midnight moves on to the new day.
    private DateOnly Today => DateOnly.FromDateTime(DateTimeProvider.UtcNow.ToLocalTime());

    protected override async Task OnInitializedAsync()
    {
        _isLoading = true;
        await LoadData();
    }

    private async Task LoadData()
    {
        var version = _refreshGate.Claim();
        var cancellationToken = _disposed.Token;
        _hasError = false;
        var user = await LoginService.GetLoggedUser();
        if (!_refreshGate.IsCurrent(version)) return;
        if (user is null)
        {
            _subscriptions = [];
            _isLoading = false;
            StateHasChanged();
            return;
        }

        _currency = await SettingsService.GetCurrencyAsync();
        if (!_refreshGate.IsCurrent(version)) return;

        var result = await SnapshotStore.RefreshRecurringTransactionsAsync(
            user.UserId,
            _currency.ShortName,
            _refreshGate,
            version,
            async () => ActiveSubscriptions(await RecurringTransactionDetectorHttpClient.GetRecurringTransactions(user.UserId, _currency.Id, cancellationToken)),
            onSnapshotPainted: ShowData,
            onSnapshotMissing: ShowLoading,
            onRefreshed: ShowData);
        if (!_refreshGate.IsCurrent(version)) return;

        _isLoading = false;
        _hasError = result.IsBlockingFailure;
        if (_hasError)
        {
            Logger.LogError(result.Error, "Unable to load subscriptions.");
            Messages.ShowError("Unable to load subscriptions.");
        }
        StateHasChanged();
    }

    /// <summary>
    /// Keeps what the card shows. The month's total needs the charges from the start of this month; older ones and the
    /// entry ids would only grow the snapshot kept in the browser. There is no upper limit: the server reads up to the
    /// UTC day, which may already be in the next month, and a snapshot painted after midnight needs that charge.
    /// </summary>
    private List<RecurringTransactionResult> ActiveSubscriptions(IEnumerable<RecurringTransactionResult> recurring)
    {
        var monthStart = CalendarMonth.Of(Today).FirstDay;
        var active = recurring.Where(x => !x.IsIncome && !x.IsMuted && !x.IsCancelled).ToList();
        foreach (var subscription in active)
        {
            subscription.Charges = subscription.Charges.Where(charge => DateOnly.FromDateTime(charge.Date) >= monthStart).ToList();
            subscription.Entries = [];
        }

        return active;
    }

    private Task ShowData(List<RecurringTransactionResult> subscriptions)
    {
        _subscriptions = subscriptions;
        _isLoading = false;
        return InvokeAsync(StateHasChanged);
    }

    private Task ShowLoading()
    {
        _isLoading = true;
        return InvokeAsync(StateHasChanged);
    }

    // Supersedes a request still in flight, so it neither renders nor overwrites the snapshot of a later visit, and
    // cancels it, so the server stops working on it.
    public void Dispose()
    {
        _refreshGate.Claim();
        _disposed.Cancel();
        _disposed.Dispose();
    }
}