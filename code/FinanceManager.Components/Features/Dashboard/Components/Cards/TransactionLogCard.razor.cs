using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

/// <summary>
/// The latest transactions, whatever their date, with the day groups and rows of the Transactions page. Read-only: "View all" leads
/// to the page, where entries can be edited.
/// </summary>
public partial class TransactionLogCard : IDisposable
{
    private bool _isLoading;
    private bool _disposed;
    private bool _hasError;
    private int? _userId;
    private IReadOnlyList<TransactionHistoryItem> _entries = [];
    private List<TransactionDayGroup> _dayGroups = [];
    private bool _hasOlderEntries;
    private TransactionRowEnrichment _enrichment = default!;
    private readonly RefreshVersionGate _refreshGate = new();

    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public int Count { get; set; } = 10;

    [Inject] public required ILogger<TransactionLogCard> Logger { get; set; }
    [Inject] public required TransactionLogHttpClient TransactionLogHttpClient { get; set; }
    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }
    [Inject] public required InvestmentValuationHttpClient InvestmentValuationHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required DashboardCardsSnapshotStore SnapshotStore { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }

    protected override void OnInitialized()
    {
        _enrichment = new(BondDetailsHttpClient, InvestmentValuationHttpClient, SettingsService, Logger);
        Messages.Changed += OnMessagesChanged;
    }

    // An entry deleted on the transactions page is hidden here as well while it can still be undone.
    private void OnMessagesChanged() => _ = InvokeAsync(() =>
    {
        if (_disposed) return;
        GroupEntries();
        StateHasChanged();
    });

    private void GroupEntries() => _dayGroups = TransactionDayGroup.Build(
        [.. _entries.Where(entry => !Messages.IsDeleted(entry.Key))], lastDayMayContinue: _hasOlderEntries);

    protected override async Task OnInitializedAsync()
    {
        await LoadData();
    }

    private async Task LoadData()
    {
        var version = _refreshGate.Claim();
        var user = await LoginService.GetLoggedUser();
        if (_disposed || !_refreshGate.IsCurrent(version)) return;
        _userId = user?.UserId;
        if (user is null)
        {
            _entries = [];
            _dayGroups = [];
            _isLoading = false;
            _hasError = false;
            StateHasChanged();
            return;
        }

        var result = await SnapshotStore.RefreshTransactionLogAsync(
            user.UserId,
            Count,
            _refreshGate,
            version,
            // Stored prices only: the card must not wait for an external price provider.
            async () => await TransactionLogHttpClient.GetItemsPageDto(user.UserId, TransactionLogQuery.Latest(Count), recoverPrices: false),
            onSnapshotPainted: ShowData,
            onSnapshotMissing: ShowLoading,
            onRefreshed: ShowData);
        if (_disposed || !_refreshGate.IsCurrent(version)) return;

        _isLoading = false;
        _hasError = result.IsBlockingFailure;
        if (_hasError)
        {
            Logger.LogError(result.Error, "Failed to load the transaction log.");
        }
        StateHasChanged();
    }

    private Task ShowData(TransactionLogItemsPageDto data)
    {
        if (_disposed) return Task.CompletedTask;

        var page = TransactionLogHttpClient.ToHistoryPage(data);
        _entries = page.Items;
        _hasOlderEntries = page.NextCursor is not null;
        GroupEntries();
        _isLoading = false;
        _hasError = false;
        _enrichment.Reset();
        _ = EnrichAsync();
        return InvokeAsync(StateHasChanged);
    }

    private async Task EnrichAsync()
    {
        if (await _enrichment.LoadAsync(_entries) && !_disposed) StateHasChanged();
    }

    private Task ShowLoading()
    {
        if (_disposed) return Task.CompletedTask;

        _isLoading = true;
        _hasError = false;
        return InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        _disposed = true;
        Messages.Changed -= OnMessagesChanged;
        _enrichment.Dispose();
    }
}