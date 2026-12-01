using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Transactions.Components;

public partial class AddTransactionDialog : ComponentBase
{
    private AddTransactionKind _kind = AddTransactionKind.Cash;
    private bool _wasVisible;
    private bool _focusPending;
    private bool _isSaving;
    private ElementReference _dialogBody;

    [Inject] public required ISettingsService SettingsService { get; set; }

    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<bool> VisibleChanged { get; set; }

    /// <summary>The kind the dialog opens on.</summary>
    [Parameter] public AddTransactionKind InitialKind { get; set; } = AddTransactionKind.Cash;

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
            _kind = InitialKind;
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
}