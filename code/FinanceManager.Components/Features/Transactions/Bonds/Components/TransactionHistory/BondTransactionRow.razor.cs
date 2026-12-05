using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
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

    [Parameter] public required BondEntry Entry { get; set; }
    [Parameter] public string? BondName { get; set; }
    [Parameter] public BondDetails? BondDetails { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required BondTransactionsHttpClient BondTransactionsHttpClient { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required ILogger<BondTransactionRow> Logger { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }

    // The accrual model walks one day at a time from the posting date, so only expanded rows are valued.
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
        try
        {
            _valuation = BondEntryValuation.TryCompute(Entry, BondDetails, DateOnly.FromDateTime(DateTimeProvider.UtcNow));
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
        $"change {(Entry.ValueChange >= 0 ? "+" : "")}{FormatUnits(Entry.ValueChange)} units; transaction details";

    private static string FormatUnits(decimal value) => value.ToString("0.####");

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