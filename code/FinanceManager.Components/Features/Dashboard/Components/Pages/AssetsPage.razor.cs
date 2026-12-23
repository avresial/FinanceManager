using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components.Pages;

public partial class AssetsPage : ComponentBase
{
    private static readonly DashboardGridCard[] _cards =
    [
        new("assets-history", "Assets value over time", new(12, 12), DashboardCardPreview.Area),
        new("assets-distribution", "Assets distribution", new(4, 6), DashboardCardPreview.Donut),
        new("investments-value", "Investments value", new(6, 8), DashboardCardPreview.Lines),
        new("holdings", "Holdings", new(6, 6), DashboardCardPreview.List),
        new("dividends", "Dividend income", new(6, 6), DashboardCardPreview.List),
        new("portfolio-return", "Portfolio return", new(6, 12), DashboardCardPreview.Figures),
        new("return-attribution", "Return attribution", new(4, 6), DashboardCardPreview.Bars),
        new("investment-paycheck", "Investment paycheck", new(4, 6), DashboardCardPreview.Figures),
        new("investment-rate", "Investment rate", new(4, 6), DashboardCardPreview.Bars),
        new("diversification", "Asset diversification", new(6, 6), DashboardCardPreview.Gauge),
        new("fee-drag", "ETF fee drag", new(6, 6), DashboardCardPreview.Bars),
    ];
    // Cards that reload when the selected range changes and report it through RefreshingChanged.
    private static readonly string[] _rangeDependentCards = ["assets-history", "assets-distribution", "portfolio-return", "return-attribution", "investments-value", "holdings"];
    // Cards whose reload for the selected range is in flight; their frames show the refresh indicator.
    private readonly HashSet<string> _refreshingCards = [];
    // Cards that still owe a reload for a range the user picked. Only those reloads show the indicator:
    // the first load and background revalidation of a painted snapshot stay silent, and a cache miss
    // shows the card's own loading state instead. #985
    private readonly HashSet<string> _pendingRangeChangeCards = [];

    private string _displayCurrency = string.Empty;

    [Inject] public required ISettingsService Settings { get; set; }
    [Inject] public required AssetsHttpClient AssetsHttpClient { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; } = DateTime.UtcNow;

    protected override async Task OnInitializedAsync()
    {
        try
        {
            _displayCurrency = (await Settings.GetCurrencyAsync()).ShortName;
        }
        catch (Exception)
        {
            // The dividend dialog falls back to the holding's own currency when the display currency is unknown.
        }
    }

    protected override void OnInitialized()
    {
        // Same default range as the Dashboard, from the one shared entry point. #700
        var (Start, End) = DateRangeHelper.GetDefaultOverviewRange(DateTime.UtcNow);

        StartDate = Start;
        EndDate = End;

        base.OnInitialized();
    }

    // Someone who sold everything still has a history to look at, so only a user without one sees the empty state.
    private async Task<bool> HasAssetsAsync(int userId)
    {
        if (await AssetsHttpClient.HasAssets(userId)) return true;
        var (start, end) = DateRangeHelper.GetHistoryRange(DateTime.UtcNow);
        return (await AssetsHttpClient.GetAssetsTimeSeries(userId, await Settings.GetCurrencyAsync(), start, end)).Any(point => point.Value != 0);
    }

    public void DateChanged((DateTime Start, DateTime End) changed)
    {
        StartDate = changed.Start;
        EndDate = changed.End;
        _pendingRangeChangeCards.UnionWith(_rangeDependentCards);
        StateHasChanged();
    }

    // Stable callbacks let indicator-only renders leave unchanged card parameters alone.
    private Task SetHistoryRefreshing(bool refreshing) => SetCardRefreshing("assets-history", refreshing);
    private Task SetDistributionRefreshing(bool refreshing) => SetCardRefreshing("assets-distribution", refreshing);
    private Task SetInvestmentsValueRefreshing(bool refreshing) => SetCardRefreshing("investments-value", refreshing);
    private Task SetHoldingsRefreshing(bool refreshing) => SetCardRefreshing("holdings", refreshing);
    private Task SetPortfolioReturnRefreshing(bool refreshing) => SetCardRefreshing("portfolio-return", refreshing);
    private Task SetReturnAttributionRefreshing(bool refreshing) => SetCardRefreshing("return-attribution", refreshing);

    private Task SetCardRefreshing(string cardId, bool refreshing)
    {
        bool indicatorChanged;
        if (refreshing)
        {
            indicatorChanged = _pendingRangeChangeCards.Contains(cardId) && _refreshingCards.Add(cardId);
        }
        else
        {
            // Cards report only their current reload finishing, so this settles the user's range change.
            _pendingRangeChangeCards.Remove(cardId);
            indicatorChanged = _refreshingCards.Remove(cardId);
        }

        if (indicatorChanged) StateHasChanged();
        return Task.CompletedTask;
    }
}