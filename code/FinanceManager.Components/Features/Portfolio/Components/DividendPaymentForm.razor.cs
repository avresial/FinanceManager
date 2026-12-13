using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace FinanceManager.Components.Features.Portfolio.Components;

/// <summary>The record/edit dividend form in a dialog frame; the fields, lookups and save flow live in <see cref="DividendPaymentFormBody"/>.</summary>
public partial class DividendPaymentForm : ComponentBase
{
    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<bool> VisibleChanged { get; set; }
    [Parameter] public DividendPaymentDto? Payment { get; set; }
    [Parameter] public string DefaultCurrency { get; set; } = string.Empty;
    [Parameter] public EventCallback OnSaved { get; set; }

    private string Title => Payment is null ? "Record dividend" : "Edit dividend";

    private bool _isSaving;

    private Task OnKeyDown(KeyboardEventArgs args) =>
        args.Key == "Escape" && Visible && !_isSaving ? CloseAsync() : Task.CompletedTask;

    private void OnSavingChanged(bool saving) => _isSaving = saving;

    private Task CloseAsync() => VisibleChanged.InvokeAsync(false);
}