using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components.Pages;

public partial class LiabilitiesPage : ComponentBase
{
    private static readonly DashboardGridCard[] _cards =
    [
        new("liabilities-history", "Liabilities over time", new(12, 12), DashboardCardPreview.Area),
        new("liabilities-distribution", "Liabilities distribution", new(4, 6), DashboardCardPreview.Donut),
    ];
    // Cards whose reload for the selected range is in flight; their frames show the refresh indicator.
    private readonly HashSet<string> _refreshingCards = [];

    [Inject] public required LiabilitiesHttpClient LiabilitiesHttpClient { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; } = DateTime.UtcNow;

    protected override void OnInitialized()
    {
        // Same default range as the Dashboard, from the one shared entry point. #700
        var (Start, End) = DateRangeHelper.GetDefaultOverviewRange(DateTime.UtcNow);

        StartDate = Start;
        EndDate = End;

        base.OnInitialized();
    }

    // Someone who paid everything off still has a history to look at, so only a user without one sees the empty state.
    private async Task<bool> HasLiabilitiesAsync(int userId)
    {
        if (await LiabilitiesHttpClient.HasLiabilities(userId)) return true;
        var (start, end) = DateRangeHelper.GetHistoryRange(DateTime.UtcNow);
        return await LiabilitiesHttpClient.GetLiabilitiesTimeSeries(userId, start, end).AnyAsync(point => point.Value != 0);
    }

    public void DateChanged((DateTime Start, DateTime End) changed)
    {
        StartDate = changed.Start;
        EndDate = changed.End;
        StateHasChanged();
    }

    // Stable callbacks let indicator-only renders leave unchanged card parameters alone.
    private Task SetHistoryRefreshing(bool refreshing) => SetCardRefreshing("liabilities-history", refreshing);
    private Task SetDistributionRefreshing(bool refreshing) => SetCardRefreshing("liabilities-distribution", refreshing);

    private Task SetCardRefreshing(string cardId, bool refreshing)
    {
        if (refreshing) _refreshingCards.Add(cardId);
        else _refreshingCards.Remove(cardId);
        StateHasChanged();
        return Task.CompletedTask;
    }
}