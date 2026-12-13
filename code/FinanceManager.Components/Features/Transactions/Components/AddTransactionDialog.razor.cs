using FinanceManager.Components.Features.Transactions.Cash.Models;
using FinanceManager.Components.Features.Transactions.Investments.Services;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Components;

public partial class AddTransactionDialog : ComponentBase, IDisposable
{
    private AddTransactionKind _kind = AddTransactionKind.Cash;
    private bool _wasVisible;
    private bool _focusPending;
    private bool _isSaving;
    private ElementReference _dialogBody;
    private CashEntryPrefill? _cashPrefill;
    private bool _openWithPrefill;
    private int _formVersion;
    private Snackbar? _proceedsPrompt;

    [Inject] public required ISnackbar Snackbar { get; set; }

    [Inject] public required ISettingsService SettingsService { get; set; }

    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<bool> VisibleChanged { get; set; }

    /// <summary>The kind the dialog opens on.</summary>
    [Parameter] public AddTransactionKind InitialKind { get; set; } = AddTransactionKind.Cash;
    [Parameter] public MaturedBondHoldingDto? Redemption { get; set; }

    /// <summary>
    /// Raised after an investment trade or dividend payment is saved. Cash and bond forms announce their saves through
    /// <c>TransactionDataSynchronizationService</c> themselves; the investment and dividend form bodies do not, so the host announces them.
    /// </summary>
    [Parameter] public EventCallback OnSaved { get; set; }

    private string DefaultCurrencyCode => SettingsService.GetCurrency().ShortName;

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
            _isSaving = false;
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

    private Task OnKeyDown(KeyboardEventArgs args) => args.Key == "Escape" && !_isSaving ? CloseAsync() : Task.CompletedTask;

    private void OnKindChanged(AddTransactionKind kind)
    {
        if (!_isSaving) _kind = kind;
    }

    private void OnSavingChanged(bool saving) => _isSaving = saving;

    private Task CloseAsync() => _isSaving ? Task.CompletedTask : VisibleChanged.InvokeAsync(false);

    private async Task OnEntrySavedAsync()
    {
        await OnSaved.InvokeAsync();
        await CloseAsync();
    }

    // The form leaves the announcement to this host. A new sale moves no cash by itself, so Assets would show the sold
    // amount as lost: one message says the sale was added and offers the matching inflow, prefilled. Nothing is booked
    // unless the user accepts, and the prompt stays until they accept or close it.
    private Task OnInvestmentAddedAsync(InvestmentTransactionDto trade)
    {
        RemoveProceedsPrompt();
        if (InvestmentSaleProceeds.ForSale(trade) is CashEntryPrefill proceeds)
        {
            _proceedsPrompt = Snackbar.Add($"Sale added. Record the {proceeds.Amount:N2} {proceeds.CurrencyCode} proceeds as cash?", Severity.Normal, config =>
            {
                // Appended: the property already holds MudBlazor's severity classes. Scopes the one-line action style in app.css.
                config.SnackbarTypeClass += " fm-sale-proceeds-prompt";
                config.Icon = Icons.Material.Filled.CheckCircle;
                config.IconColor = Color.Success;
                config.Action = "Record cash";
                config.ActionVariant = Variant.Text;
                config.ActionColor = Color.Inherit;
                config.ShowCloseIcon = true;
                config.RequireInteraction = true;
                config.OnClick = _ => InvokeAsync(() => RecordProceedsAsync(proceeds));
            });
        }
        // The form already said an unpriced instrument was added.
        else if (trade.AutomaticPricesAvailable)
            Snackbar.Add("Transaction added.", Severity.Success);

        return Task.CompletedTask;
    }

    private async Task RecordProceedsAsync(CashEntryPrefill proceeds)
    {
        _cashPrefill = proceeds;
        _kind = AddTransactionKind.Cash;
        _formVersion++;
        if (Visible)
        {
            StateHasChanged();
            return;
        }

        _openWithPrefill = true;
        await VisibleChanged.InvokeAsync(true);
    }

    // The prompt outlives the page in the snackbar provider; its action would reach a dialog that is gone.
    public void Dispose() => RemoveProceedsPrompt();

    private void RemoveProceedsPrompt()
    {
        if (_proceedsPrompt is not null) Snackbar.Remove(_proceedsPrompt);
        _proceedsPrompt = null;
    }
}