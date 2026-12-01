using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Investments.Services;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Dashboard.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Components;

public partial class AddTransactionDialog : ComponentBase, IDisposable
{
    private TransactionKind _kind = TransactionKind.Cash;
    private bool _wasVisible;
    private bool _focusPending;
    private ElementReference _dialogBody;
    private CashEntryPrefill? _cashPrefill;
    private bool _openWithPrefill;
    private int _formVersion;
    private Snackbar? _proceedsPrompt;

    [Inject] public required ISnackbar Snackbar { get; set; }

    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<bool> VisibleChanged { get; set; }

    /// <summary>The kind the dialog opens on.</summary>
    [Parameter] public TransactionKind InitialKind { get; set; } = TransactionKind.Cash;

    /// <summary>
    /// Raised after an investment trade is saved. Cash and bond forms announce their saves through
    /// <c>TransactionDataSynchronizationService</c> themselves; the investment form does not, so the host announces this one.
    /// </summary>
    [Parameter] public EventCallback OnSaved { get; set; }

    protected override void OnParametersSet()
    {
        if (Visible && !_wasVisible)
        {
            if (_openWithPrefill)
                _openWithPrefill = false;
            else
            {
                _cashPrefill = null;
                _kind = InitialKind;
            }
            _focusPending = true;
        }
        _wasVisible = Visible;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_focusPending || !Visible) return;
        _focusPending = false;
        // The key handler only hears Escape while focus is inside the dialog, so move it there on open.
        try
        {
            await _dialogBody.FocusAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or JSException or TaskCanceledException)
        {
            // Focus is a convenience; the dialog works without it.
        }
    }

    private Task OnKeyDown(KeyboardEventArgs args) => args.Key == "Escape" ? CloseAsync() : Task.CompletedTask;

    private void OnKindChanged(TransactionKind kind) => _kind = kind;

    private Task CloseAsync() => VisibleChanged.InvokeAsync(false);

    private async Task OnInvestmentSavedAsync()
    {
        await OnSaved.InvokeAsync();
        await CloseAsync();
    }

    // A new sale moves no cash by itself, so Assets would show the sold amount as lost. The user is offered the matching
    // inflow, prefilled; nothing is booked unless they accept.
    private Task OnInvestmentAddedAsync(InvestmentTransactionDto trade)
    {
        if (InvestmentSaleProceeds.ForSale(trade) is not CashEntryPrefill proceeds) return Task.CompletedTask;

        _proceedsPrompt = Snackbar.Add($"Record the {proceeds.Amount:N2} {proceeds.CurrencyCode} proceeds as cash?", Severity.Info, config =>
        {
            config.Action = "Record cash";
            config.ActionColor = Color.Primary;
            config.ShowCloseIcon = true;
            config.VisibleStateDuration = 12000;
            config.OnClick = _ => InvokeAsync(() => RecordProceedsAsync(proceeds));
        });
        return Task.CompletedTask;
    }

    private async Task RecordProceedsAsync(CashEntryPrefill proceeds)
    {
        _cashPrefill = proceeds;
        _kind = TransactionKind.Cash;
        _formVersion++;
        if (Visible)
        {
            StateHasChanged();
            return;
        }

        _openWithPrefill = true;
        await VisibleChanged.InvokeAsync(true);
    }

    public void Dispose()
    {
        // The prompt outlives the page in the snackbar provider; its action would reach a dialog that is gone.
        if (_proceedsPrompt is not null) Snackbar.Remove(_proceedsPrompt);
    }
}