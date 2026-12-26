using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Dashboard.Dtos;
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
    private long? _loadedEntryId;
    private bool? _loadedInitiallyExpanded;

    [Parameter] public int? UserId { get; set; }
    [Parameter] public required CashEntry Entry { get; set; }
    [Parameter] public required string Currency { get; set; }
    [Parameter] public IReadOnlyList<TransactionHistoryItem>? LoadedItems { get; set; }
    [Parameter] public bool IsMobile { get; set; }

    /// <summary>Leaves out the edit and delete buttons, and with them the row's own edit and delete windows.</summary>
    [Parameter] public bool ReadOnly { get; set; }

    /// <summary>The pooled balance of <see cref="Currency"/> after this entry; the balance column and details show only when it is known.</summary>
    [Parameter] public decimal? BalanceAfter { get; set; }

    [Parameter] public bool InitiallyExpanded { get; set; }

    [Inject] public required StatusMessages Messages { get; set; }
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

    private (int Count, decimal Net, string Noun) LabelTotal(IReadOnlyList<TransactionHistoryItem>? items)
    {
        if (items is null || string.IsNullOrWhiteSpace(FirstLabel)) return (0, 0, "");
        var amounts = items.OfType<CurrencyTransactionHistoryItem>()
            .Where(item => string.Equals(item.Currency, Currency, StringComparison.OrdinalIgnoreCase) &&
                (item.Entry.Labels?.Any(label => string.Equals(label.Name, FirstLabel, StringComparison.OrdinalIgnoreCase)) ?? false))
            .Select(item => item.Entry.ValueChange).ToArray();
        return (amounts.Length, amounts.Sum(), amounts.All(x => x > 0) || amounts.All(x => x < 0) ? "payments" : "entries");
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";

    private Task ShowEditOverlay()
    {
        _updateEntryVisibility = true;
        return Task.CompletedTask;
    }

    private void Delete()
    {
        // It is sent seconds later, when this row may show another entry.
        var id = Entry.EntryId;
        Messages.Delete(TransactionHistoryItem.KeyOf(TransactionKind.Cash, id), GetTitle(), async () =>
        {
            await CashTransactionsHttpClient.DeleteAsync(id);
            return null;
        }, TransactionDataSynchronizationService.NotifyTransactionsChangedAsync);
    }

    private Task HideOverlay()
    {
        _updateEntryVisibility = false;
        StateHasChanged();
        return Task.CompletedTask;
    }
}