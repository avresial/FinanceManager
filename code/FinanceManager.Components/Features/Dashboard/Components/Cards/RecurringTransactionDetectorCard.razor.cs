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
    private bool _disposed;
    private bool _hasError;
    private Currency _currency = DefaultCurrency.PLN;
    private List<RecurringTransactionResult> _subscriptions = [];
    private readonly RefreshVersionGate _refreshGate = new();

    [Parameter] public string Height { get; set; } = "300px";

    [Inject] public required ILogger<RecurringTransactionDetectorCard> Logger { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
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
        _hasError = false;
        var user = await LoginService.GetLoggedUser();
        if (_disposed || !_refreshGate.IsCurrent(version)) return;
        if (user is null)
        {
            _subscriptions = [];
            _isLoading = false;
            StateHasChanged();
            return;
        }

        _currency = await SettingsService.GetCurrencyAsync();
        if (_disposed || !_refreshGate.IsCurrent(version)) return;

        var result = await SnapshotStore.RefreshRecurringTransactionsAsync(
            user.UserId,
            _currency.ShortName,
            _refreshGate,
            version,
            async () => ActiveSubscriptions(await RecurringTransactionDetectorHttpClient.GetRecurringTransactions(user.UserId)),
            onSnapshotPainted: ShowData,
            onSnapshotMissing: ShowLoading,
            onRefreshed: ShowData);
        if (_disposed || !_refreshGate.IsCurrent(version)) return;

        _isLoading = false;
        _hasError = result.IsBlockingFailure;
        if (_hasError)
        {
            Logger.LogError(result.Error, "Unable to load subscriptions.");
            Snackbar.Add("Unable to load subscriptions.", Severity.Error);
        }
        StateHasChanged();
    }

    /// <summary>
    /// Keeps what the card shows. The month's total needs this month's charges; older ones and the entry ids would only
    /// grow the snapshot kept in the browser.
    /// </summary>
    private List<RecurringTransactionResult> ActiveSubscriptions(IEnumerable<RecurringTransactionResult> recurring)
    {
        var month = CalendarMonth.Of(Today);
        var active = recurring.Where(x => !x.IsIncome && !x.IsMuted && !x.IsCancelled).ToList();
        foreach (var subscription in active)
        {
            subscription.Charges = subscription.Charges.Where(charge => CalendarMonth.Of(charge.Date) == month).ToList();
            subscription.Entries = [];
        }

        return active;
    }

    private Task ShowData(List<RecurringTransactionResult> subscriptions)
    {
        if (_disposed) return Task.CompletedTask;

        _subscriptions = subscriptions;
        _isLoading = false;
        return InvokeAsync(StateHasChanged);
    }

    private Task ShowLoading()
    {
        if (_disposed) return Task.CompletedTask;

        _isLoading = true;
        return InvokeAsync(StateHasChanged);
    }

    public void Dispose() => _disposed = true;
}