using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Portfolio.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace FinanceManager.Components.Features.Portfolio.Components;

public partial class DividendPaymentHistory : ComponentBase, IDisposable
{
    [Parameter] public string? Height { get; set; }
    [Parameter] public string DefaultCurrency { get; set; } = string.Empty;
    [Inject] public required DividendPaymentHttpClient DividendPaymentHttpClient { get; set; }
    [Inject] public required ILoginService Login { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required TransactionsSnapshotStore TransactionsSnapshots { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    // Publishes that holdings or dividends changed, so the navigation menu re-evaluates its cached "Assets" link.
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    private const int _historyPageSize = 20;
    private readonly RefreshVersionGate _historyGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private List<DividendPaymentDto> _payments = [];
    private DividendYearTotal? _total;
    private bool _refreshing;
    private bool _isLoading;
    private bool _isHistoryLoading;
    private int _historyPage = 1;
    private bool _hasMore;
    private string? _error;
    private bool _editVisible;
    private DividendPaymentDto? _editingPayment;
    private bool _savingEdit;
    private MudButton? _recordButton;
    // One-shot focus move, applied after the render that makes the target available.
    private bool _focusRecordButton;
    private bool Busy => _refreshing || _isHistoryLoading || _savingEdit;

    // The same payments are on the Transactions page, so one deleted there is gone here too.
    private List<DividendPaymentDto> Payments => [.. _payments.Where(payment => !Messages.IsDeleted(KeyOf(payment)))];

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += Refresh;
        TransactionDataSynchronizationService.TransactionsChanged += TransactionsChanged;
        return ReloadHistoryAsync();
    }

    private void TransactionsChanged() => _ = InvokeAsync(async () =>
    {
        await ReloadHistoryAsync();
        StateHasChanged();
    });

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Closing the dialog hands focus back to the Record button once it is enabled again (it is disabled while a save reloads the history).
        if (_focusRecordButton && !_editVisible && !Busy && _recordButton is not null)
        {
            _focusRecordButton = false;
            await _recordButton.FocusAsync();
        }
    }

    private async Task ReloadHistoryAsync()
    {
        var version = _historyGate.Claim();
        var ct = _lifetime.Token;
        _refreshing = _isLoading = true;
        _payments.Clear();
        _hasMore = false;
        _total = null;
        _isHistoryLoading = false;
        _error = null;
        try
        {
            var user = await Login.GetLoggedUser();
            if (!_historyGate.IsCurrent(version)) return;
            if (user is null)
            {
                _error = "Could not load dividend payments.";
                return;
            }
            var started = DateTime.UtcNow;
            var key = $"dividend-payments:v1:{user.UserId}:{DefaultCurrency}";
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<PortfolioCardSnapshot<DividendPaymentPage>, DividendPaymentPage>
            {
                Key = key,
                Gate = _historyGate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.Scope == key && snapshot.Model is { Page: 1, Items: not null, YearTotal: DividendYearTotal total }
                    && total.Year == started.Year && total.Currency == DefaultCurrency ? snapshot.Model : null,
                CanPaintSnapshotAsync = async snapshot => await TransactionsSnapshots.GetLastChangeAsync(user.UserId) is not DateTime changed
                    || snapshot.FetchedAtUtc > changed,
                FetchAsync = async () => await DividendPaymentHttpClient.GetHistoryPageAsync(1, _historyPageSize, ct),
                ToSnapshot = page => new() { Scope = key, Model = page, FetchedAtUtc = started },
                OnSnapshotPainted = Paint,
                OnRefreshed = Paint
            });
            if (_historyGate.IsCurrent(version) && result.Error is not null) _error = "Could not load dividend payments.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_historyGate.IsCurrent(version)) _error = "Could not load dividend payments.";
        }
        finally { if (_historyGate.IsCurrent(version)) _refreshing = _isLoading = false; }
    }

    private Task Paint(DividendPaymentPage page)
    {
        _payments = [.. page.Items];
        _total = page.YearTotal;
        _historyPage = page.Page;
        _hasMore = (long)page.Page * page.PageSize < page.TotalCount;
        _isLoading = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task LoadOlderPaymentsAsync()
    {
        if (!_hasMore || Busy) return;
        var version = _historyGate.Claim();
        var ct = _lifetime.Token;
        _isHistoryLoading = true;
        _error = null;
        try
        {
            var page = await DividendPaymentHttpClient.GetHistoryPageAsync(_historyPage + 1, _historyPageSize, ct);
            if (ct.IsCancellationRequested || !_historyGate.IsCurrent(version)) return;
            var known = _payments.Select(x => x.Id).ToHashSet();
            _payments.AddRange(page.Items.Where(x => known.Add(x.Id)));
            _historyPage = page.Page;
            _hasMore = (long)page.Page * page.PageSize < page.TotalCount;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (_historyGate.IsCurrent(version)) _error = "Could not load older dividend payments."; }
        finally { if (_historyGate.IsCurrent(version)) _isHistoryLoading = false; }
    }

    private void ShowRecord()
    {
        if (Busy) return;
        _editingPayment = null;
        _editVisible = true;
    }

    private void ShowEdit(DividendPaymentDto payment)
    {
        if (Busy) return;
        _editingPayment = payment;
        _editVisible = true;
    }

    private void OnSavingChanged(bool saving) => _savingEdit = saving;

    private void OnDialogKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape") CloseEdit();
    }

    private bool UpdatingTotal => _payments.Any(p => p.PaymentDate.Year == _total?.Year && Messages.IsDeleted(KeyOf(p)));

    private void CloseEdit()
    {
        if (_savingEdit) return;
        _editVisible = false;
        _editingPayment = null;
        _focusRecordButton = true;
    }

    // Keep the ledger's accepted precision while retaining the usual two decimal places for whole amounts.
    private static string FormatCashReceived(DividendPaymentDto payment) =>
        MoneyFormatter.FormatPrecise(payment.Amount, payment.Currency);

    private async Task OnDividendSavedAsync()
    {
        _editVisible = false;
        _editingPayment = null;
        _focusRecordButton = true;
        await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
    }

    private void Delete()
    {
        if (Busy || _editingPayment is not DividendPaymentDto payment) return;
        CloseEdit();
        Messages.Delete(KeyOf(payment), $"{payment.Ticker} dividend", async () =>
        {
            await DividendPaymentHttpClient.DeleteAsync(payment.Id);
            return null;
        }, TransactionDataSynchronizationService.NotifyTransactionsChangedAsync);
    }

    private static string KeyOf(DividendPaymentDto payment) => TransactionHistoryItem.KeyOf(TransactionKind.Dividend, payment.Id);

    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        TransactionDataSynchronizationService.TransactionsChanged -= TransactionsChanged;
        Messages.Changed -= Refresh;
        _historyGate.Claim();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}