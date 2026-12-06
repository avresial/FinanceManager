using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Valuation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Bonds.Components.TransactionHistory;

public partial class BondTransactionRow
{
    private bool _expanded;
    private bool _updateEntryVisibility;
    private bool _removeEntryVisibility;
    private BondEntryValuation? _valuation;
    // What the last valuation was computed from; the details are compared by reference, as the page replaces them when it reloads.
    private (long EntryId, DateTime PostingDate, decimal UnitsChange, BondDetails? Details, DateOnly Today)? _valuationInputs;

    [Parameter] public required BondEntry Entry { get; set; }
    [Parameter] public string? BondName { get; set; }
    [Parameter] public BondDetails? BondDetails { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>The pooled units of this bond after the entry; the position line and details show only when it is known.</summary>
    [Parameter] public decimal? PositionAfter { get; set; }

    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required ILogger<BondTransactionRow> Logger { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }

    // The accrual model walks one day at a time from the posting date, so only expanded rows are valued,
    // and only when an input changed since the last computation (the parent re-renders the row often).
    protected override void OnParametersSet()
    {
        if (_expanded) RefreshValuation();
    }

    private void ToggleExpanded()
    {
        _expanded = !_expanded;
        if (_expanded) RefreshValuation();
    }

    private void RefreshValuation()
    {
        var today = DateOnly.FromDateTime(DateTimeProvider.UtcNow);
        var inputs = (Entry.EntryId, Entry.PostingDate, Entry.ValueChange, BondDetails, today);
        if (_valuationInputs == inputs) return;
        _valuationInputs = inputs;

        try
        {
            _valuation = BondEntryValuation.TryCompute(Entry, BondDetails, today);
        }
        catch (Exception ex)
        {
            // Bad calculation-method data (an unparsable date, an unsupported capitalization) hides the block.
            Logger.LogDebug(ex, "Could not compute bond valuation for entry {EntryId}", Entry.EntryId);
            _valuation = null;
        }
    }

    private void OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key is "Enter" or " " or "Spacebar")
            ToggleExpanded();
    }

    private string GetTitle() =>
        BondDetails is not null && !string.IsNullOrWhiteSpace(BondDetails.Name) ? BondDetails.Name : BondName ?? "Bond";

    private string GetAccessibleName() =>
        $"{GetTitle()}, {DateFormatter.FormatDateTime(Entry.PostingDate.ToLocalTime())}, " +
        $"change {(Entry.ValueChange >= 0 ? "+" : "")}{FormatUnits(Entry.ValueChange)} units" +
        (PositionAfter is decimal position ? $", position {FormatUnits(position)} units" : "") + "; transaction details";

    private static string FormatUnits(decimal value) => UnitsFormatter.Format(value);

    private Task ShowEditOverlay()
    {
        _updateEntryVisibility = true;
        return Task.CompletedTask;
    }

    private Task ShowRemoveOverlay()
    {
        _removeEntryVisibility = true;
        return Task.CompletedTask;
    }

    private Task HideOverlay()
    {
        _updateEntryVisibility = false;
        _removeEntryVisibility = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task ConfirmRemove()
    {
        _removeEntryVisibility = false;
        _expanded = false;

        try
        {
            await BondTransactionsHttpClient.DeleteAsync(Entry.EntryId);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error while removing entry");
            Snackbar.Add("Could not remove the entry. Please try again.", Severity.Error);
            _removeEntryVisibility = true;
            return;
        }

        await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
        await InvokeAsync(StateHasChanged);
    }
}