using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Components.Dialogs;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using System.Globalization;

namespace FinanceManager.Components.Features.Portfolio.Components;

public partial class DividendPaymentHistory : ComponentBase, IDisposable
{
    [Parameter] public string? Height { get; set; }
    [Parameter] public string DefaultCurrency { get; set; } = string.Empty;
    [Inject] public required DividendPaymentHttpClient DividendPaymentHttpClient { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required IDialogService DialogService { get; set; }
    // Publishes that holdings or dividends changed, so the navigation menu re-evaluates its cached "Assets" link.
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    private const int _historyPageSize = 20;
    private readonly RefreshVersionGate _historyGate = new();
    private CancellationTokenSource _lifetime = new();
    private List<DividendPaymentDto> _payments = [];
    private List<DividendHoldingOption> _holdings = [];
    private List<string> _availableCurrencies = [];
    private bool _isLoading;
    private bool _isHistoryLoading;
    private int _historyPage = 1;
    private bool _hasMore;
    private string? _error;
    private bool _editVisible;
    private bool _confirmingDelete;
    private DividendPaymentDto? _editingPayment;
    private bool _savingEdit;
    private MudButton? _recordButton;
    // One-shot focus move, applied after the render that makes the target available.
    private bool _focusRecordButton;
    private bool Busy => _isLoading || _isHistoryLoading || _savingEdit || _confirmingDelete;

    protected override Task OnInitializedAsync() => ReloadHistoryAsync();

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
        _isLoading = true;
        _isHistoryLoading = false;
        _error = null;
        try
        {
            var pageTask = DividendPaymentHttpClient.GetHistoryPageAsync(1, _historyPageSize, ct);
            var holdingsTask = DividendPaymentHttpClient.GetHoldingsAsync(ct);
            var currenciesTask = CurrencyHttpClient.GetAll(ct);
            await Task.WhenAll(pageTask, holdingsTask, currenciesTask);
            if (ct.IsCancellationRequested || !_historyGate.IsCurrent(version)) return;
            var page = await pageTask;
            _payments = [.. page.Items];
            _holdings = [.. await holdingsTask];
            _availableCurrencies = (await currenciesTask).Select(x => x.ShortName)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
            _historyPage = page.Page;
            _hasMore = (long)page.Page * page.PageSize < page.TotalCount;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_historyGate.IsCurrent(version)) _error = "Could not load dividend payments. Retry to refresh the history and available holdings.";
        }
        finally { if (_historyGate.IsCurrent(version)) _isLoading = false; }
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
        catch (Exception) { if (_historyGate.IsCurrent(version)) _error = "Could not load older dividend payments. Retry to refresh the history."; }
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

    // The header names what the card holds; the total is only honest while every payment is loaded, and each currency keeps its own sum.
    private string Subtitle
    {
        get
        {
            if (_isLoading || _payments.Count == 0) return "Cash received from your holdings";
            if (_hasMore) return "Latest payments";
            var totals = _payments.GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .Select(x => MoneyFormatter.Format(x.Sum(p => p.Amount), x.Key));
            return $"{(_payments.Count == 1 ? "1 payment" : $"{_payments.Count} payments")} · total {string.Join(" · ", totals)}";
        }
    }

    private void CloseEdit()
    {
        if (_savingEdit) return;
        _editVisible = false;
        _editingPayment = null;
        _focusRecordButton = true;
    }
    // Keep the ledger's accepted precision while retaining the usual two decimal places for whole amounts.
    private static string FormatCashReceived(DividendPaymentDto payment) =>
        $"{payment.Amount.ToString("#,##0.00######", CultureInfo.InvariantCulture)} {payment.Currency}";

    private async Task OnDividendSavedAsync()
    {
        _editVisible = false;
        _editingPayment = null;
        _focusRecordButton = true;
        await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
        await ReloadHistoryAsync();
    }

    private async Task ConfirmDeleteAsync(DividendPaymentDto payment)
    {
        if (Busy) return;
        var ct = _lifetime.Token;
        _confirmingDelete = true;
        try
        {
            var parameters = new DialogParameters<ConfirmDeleteDialog> { { x => x.Title, "Delete dividend" }, { x => x.Message, $"Delete {payment.Ticker} dividend received on {DateFormatter.Format(payment.PaymentDate)}?" } };
            var dialog = await DialogService.ShowAsync<ConfirmDeleteDialog>("Delete dividend", parameters);
            var result = await dialog.Result;
            if (ct.IsCancellationRequested || result is null || result.Canceled) return;
            await DividendPaymentHttpClient.DeleteAsync(payment.Id, ct);
            if (ct.IsCancellationRequested) return;
            Snackbar.Add("Dividend removed.", Severity.Success);
            await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
            await ReloadHistoryAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (HttpRequestException ex) { if (!ct.IsCancellationRequested) Snackbar.Add(ex.Message, Severity.Error); }
        finally { if (!ct.IsCancellationRequested) _confirmingDelete = false; }
    }
    public void Dispose()
    {
        _historyGate.Claim();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}