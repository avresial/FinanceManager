using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Transactions.Cash.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Transactions.Cash.Components.TransactionHistory;

public partial class TransactionRow
{
    private const string _balanceHint = "Balance after this entry";

    private bool _expanded;
    private bool _updateEntryVisibility;
    private bool _removeEntryVisibility;
    private long? _loadedEntryId;
    private bool? _loadedInitiallyExpanded;

    [Parameter] public int? UserId { get; set; }
    [Parameter] public required CashEntry Entry { get; set; }
    [Parameter] public required string Currency { get; set; }
    [Parameter] public IReadOnlyList<TransactionHistoryItem>? LoadedItems { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>The pooled balance of <see cref="Currency"/> after this entry; the balance column and details show only when it is known.</summary>
    [Parameter] public decimal? BalanceAfter { get; set; }

    [Parameter] public bool InitiallyExpanded { get; set; }

    /// <summary>True when the surrounding rows all carry the identical time, so showing it on each row says nothing.</summary>
    [Parameter] public bool SiblingsShareSameTime { get; set; }

    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required CashTransactionsHttpClient CashTransactionsHttpClient { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required ILogger<TransactionRow> Logger { get; set; }

    protected override void OnParametersSet()
    {
        if (_loadedEntryId == Entry.EntryId && _loadedInitiallyExpanded == InitiallyExpanded) return;

        _loadedEntryId = Entry.EntryId;
        _loadedInitiallyExpanded = InitiallyExpanded;
        _expanded = InitiallyExpanded;
    }

    private void ToggleExpanded()
    {
        _expanded = !_expanded;
    }

    private string GetTitle()
    {
        if (!string.IsNullOrWhiteSpace(Entry.Description))
            return Truncate(Entry.Description, 80);
        if (!string.IsNullOrWhiteSpace(Entry.ContractorDetails))
            return Truncate(Entry.ContractorDetails, 80);
        if (Entry.Labels is not null && Entry.Labels.Any())
            return Entry.Labels.First().Name;
        return "Transaction";
    }

    private string? FirstLabel => Entry.Labels?.FirstOrDefault()?.Name;

    private string AccessibleName => $"{GetTitle()}, {FirstLabel}, {DateFormatter.FormatDateTime(Entry.PostingDate.ToLocalTime())}, " +
        MoneyFormatter.FormatSigned(Entry.ValueChange, Currency) +
        (BalanceAfter is decimal balance ? $", balance after {MoneyFormatter.Format(balance, Currency)}" : "");

    private (int Count, decimal Net, string Noun) LabelTotal()
    {
        if (LoadedItems is null || string.IsNullOrWhiteSpace(FirstLabel)) return (0, 0, "");
        var amounts = LoadedItems.OfType<CurrencyTransactionHistoryItem>()
            .Where(item => string.Equals(item.Currency, Currency, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Entry.Labels?.FirstOrDefault()?.Name, FirstLabel, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Entry.ValueChange).ToArray();
        return (amounts.Length, amounts.Sum(), amounts.All(x => x > 0) || amounts.All(x => x < 0) ? "payments" : "entries");
    }

    private string GetAvatarIcon() => FirstLabel?.ToLowerInvariant().Split(' ')[0] switch
    {
        "groceries" or "food" or "supermarket" => Icons.Material.Outlined.ShoppingCart,
        "dining" or "restaurant" or "coffee" => Icons.Material.Outlined.Restaurant,
        "transport" or "transportation" or "train" => Icons.Material.Outlined.Train,
        "travel" or "flight" => Icons.Material.Outlined.Flight,
        "health" or "healthcare" or "pharmacy" => Icons.Material.Outlined.LocalHospital,
        "housing" or "rent" or "mortgage" => Icons.Material.Outlined.Home,
        "subscription" or "subscriptions" => Icons.Material.Outlined.Subscriptions,
        "salary" or "income" or "wages" => Icons.Material.Outlined.Payments,
        "loan" or "loans" => Icons.Material.Outlined.AccountBalance,
        "education" or "school" => Icons.Material.Outlined.School,
        _ => Icons.Material.Outlined.ReceiptLong
    };

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";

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
            await CashTransactionsHttpClient.DeleteAsync(Entry.EntryId);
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