using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components.Pages;

public partial class AssetsPage : ComponentBase
{
    private static readonly string[] _ranges = ["1M", "3M", "6M", "YTD", "1Y"];

    private static readonly DashboardGridCard[] _cards =
    [
        new("assets-history", "Assets value over time", new(12, 12), DashboardCardWidths.HalfToFull, DashboardCardPreview.Area),
        new("assets-distribution", "Assets distribution", new(4, 6), DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Donut),
        new("investments-value", "Investments value", new(6, 8), DashboardCardWidths.HalfToFull, DashboardCardPreview.Lines),
        new("holdings", "Holdings", new(6, 6), DashboardCardWidths.ThirdToFull, DashboardCardPreview.List),
        new("dividends", "Dividend income", new(6, 6), DashboardCardWidths.ThirdHalfOrFull, DashboardCardPreview.List),
        new("investment-earnings", "What you earned", new(6, 12), DashboardCardWidths.ThirdToFull, DashboardCardPreview.Bars),
        new("return-attribution", "Return attribution", new(4, 6), DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Bars),
        new("investment-paycheck", "Investment paycheck", new(4, 6), DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.Figures),
        new("investment-rate", "How much you invest", new(4, 6), DashboardCardWidths.ThirdToFull, DashboardCardPreview.Bars),
        new("salary-investment-rate", "Investment rate", new(4, 6), DashboardCardWidths.ThirdToFull, DashboardCardPreview.Bars),
        new("diversification", "Asset diversification", new(6, 6), DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.Gauge),
        new("fee-drag", "Fund fees", new(6, 6), DashboardCardWidths.ThirdHalfOrFull, DashboardCardPreview.List),
    ];
    // Cards that reload when the selected range changes and report it through RefreshingChanged.
    private static readonly string[] _rangeDependentCards = ["assets-history", "assets-distribution", "investment-earnings", "return-attribution", "investments-value", "holdings"];
    // Cards whose reload for the selected range is in flight; their frames show the refresh indicator.
    private readonly HashSet<string> _refreshingCards = [];
    // Cards that still owe a reload for a range the user picked. Only those reloads show the indicator:
    // the first load and background revalidation of a painted snapshot stay silent, and a cache miss
    // shows the card's own loading state instead. #985
    private readonly HashSet<string> _pendingRangeChangeCards = [];

    private string? _displayCurrency;

    [Inject] public required ISettingsService Settings { get; set; }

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
            _displayCurrency = string.Empty;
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
    private Task SetInvestmentEarningsRefreshing(bool refreshing) => SetCardRefreshing("investment-earnings", refreshing);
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