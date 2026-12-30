using ApexCharts;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Shared.Charting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Security.Claims;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminDashboard : ComponentBase
{
    private const string _barColor = "#ffab00";
    // Earlier days are dimmer, so the newest one stands out in both themes.
    private const string _earlierBarColor = "rgba(255,171,0,0.5)";
    private int _adminUserId;
    private string _chartUserId = "";
    private bool _showSignups;
    private ElementReference _activeUsersSwitch;
    private ElementReference _signupsSwitch;

    private List<ChartEntryModel>? SelectedSeries => _showSignups ? _newUsers : _dailyActiveUsers;
    private ChartEntryModel? LatestEntry => SelectedSeries?.MaxBy(entry => entry.Date);
    private int SelectedChartVersion => _showSignups ? _newUsersChartVersion : _dailyActiveUsersChartVersion;
    private ApexChartOptions<ChartEntryModel> SelectedChartOptions => _showSignups ? _newUsersChartOptions : _chartOptions;
    private bool SelectedChartFailed => _showSignups ? _newUsersLoadFailed : _dailyActiveUsersLoadFailed;

    private async Task RetryChartAsync()
    {
        if (_showSignups)
        {
            await _signupsSwitch.FocusAsync(preventScroll: true);
            await RefreshNewUsersAsync(_chartUserId);
        }
        else
        {
            await _activeUsersSwitch.FocusAsync(preventScroll: true);
            await RefreshDailyActiveUsersAsync(_chartUserId);
        }
    }

    private int? _userCount = default;
    private decimal? _totalTrackedMoney = default;
    private string? _missingTrackedBonds;
    private int? _newVisitorsToday = default;
    private bool _userCountLoadFailed;
    private bool _totalTrackedMoneyLoadFailed;
    private bool _newVisitorsTodayLoadFailed;
    private bool _dailyActiveUsersLoadFailed;
    private bool _newUsersLoadFailed;

    private readonly RefreshVersionGate _totalTrackedMoneyGate = new();
    private readonly RefreshVersionGate _userCountGate = new();
    private readonly RefreshVersionGate _newVisitorsTodayGate = new();
    private readonly ApexChartOptions<ChartEntryModel> _chartOptions = CreateChartOptions();
    private readonly ApexChartOptions<ChartEntryModel> _newUsersChartOptions = CreateChartOptions();

    private static ApexChartOptions<ChartEntryModel> CreateChartOptions() => new()
    {
        Chart = new Chart
        {
            Background = "transparent",
            Toolbar = new Toolbar { Show = false },
            Zoom = new Zoom { Enabled = false },
            Animations = new Animations { Enabled = false },
            FontFamily = "Roboto, sans-serif",
        },
        Colors = [_barColor],
        DataLabels = new DataLabels { Enabled = false },
        Legend = new Legend { Show = false },
        PlotOptions = new PlotOptions
        {
            Bar = new PlotOptionsBar { BorderRadius = 4, ColumnWidth = "60%" },
        },
        Grid = new Grid
        {
            BorderColor = "rgba(128,128,128,0.18)",
            Xaxis = new GridXAxis { Lines = new Lines { Show = false } },
        },
        Xaxis = new XAxis
        {
            Type = XAxisType.Category,
            // A month of daily bars labelled every day crammed ~30 rotated dates into an unreadable
            // band; label about a week apart, flat, and drop any that would still overlap.
            TickAmount = 6,
            TickPlacement = TickPlacement.On,
            AxisBorder = new AxisBorder { Show = false },
            AxisTicks = new AxisTicks { Show = false },
            Labels = new XAxisLabels
            {
                Rotate = 0,
                HideOverlappingLabels = true,
                Style = new AxisLabelStyle { Colors = "var(--mud-palette-text-secondary)", FontSize = "12px" },
            },
        },
        Responsive =
        [
            new Responsive<ChartEntryModel>
            {
                Breakpoint = 600,
                Options = new ApexChartOptions<ChartEntryModel>
                {
                    Xaxis = new XAxis { TickAmount = 3 },
                },
            },
        ],
        Yaxis =
        [
            new YAxis
            {
                AxisBorder = new AxisBorder { Show = false },
                AxisTicks = new AxisTicks { Show = false },
                Labels = new YAxisLabels
                {
                    // User counts are whole numbers; skip the fractional ticks (0.2, 0.4…) a small max produces.
                    Formatter = "function(v){ return Number.isInteger(v) ? v : ''; }",
                    Style = new AxisLabelStyle { Colors = "var(--mud-palette-text-secondary)", FontSize = "12px" },
                },
            },
        ],
        Tooltip = new Tooltip { Theme = Mode.Dark },
    };

    private List<ChartEntryModel>? _dailyActiveUsers;
    private List<ChartEntryModel>? _newUsers;
    private readonly RefreshVersionGate _newUsersGate = new();
    private readonly RefreshVersionGate _dailyActiveUsersGate = new();
    private int _dailyActiveUsersChartVersion;
    private int _newUsersChartVersion;

    [Inject] required public AdministrationUsersHttpClient AdministrationUsersHttpClient { get; set; }
    [Inject] required public NewVisitorsHttpClient NewVisitorsHttpClient { get; set; }
    [Inject] required public ILogger<AdminDashboard> Logger { get; set; }
    [Inject] required public AdminDashboardSnapshotStore SnapshotStore { get; set; }
    [Inject] required public ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] required public AuthenticationStateProvider AuthenticationStateProvider { get; set; }

    /// <summary>Paints the admin card and chart snapshots while refreshing them and loading the other dashboard metrics.</summary>
    protected override async Task OnInitializedAsync()
    {
        try
        {
            var authState = await AuthenticationStateProvider.GetAuthenticationStateAsync();
            var userId = authState.User.FindFirst(ClaimTypes.Sid)?.Value;
            if (authState.User.Identity?.IsAuthenticated != true || !authState.User.IsInRole("Admin")
                || !int.TryParse(userId, out var adminUserId))
                throw new InvalidOperationException("An authenticated admin user is required.");

            _adminUserId = adminUserId;
            _chartUserId = userId!;

            await Task.WhenAll(
                LoadUserCountAsync(adminUserId),
                LoadNewVisitorsTodayAsync(adminUserId),
                RefreshNewUsersAsync(userId!),
                RefreshDailyActiveUsersAsync(userId!),
                LoadTotalTrackedMoneyAsync(adminUserId));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error loading admin dashboard data.");
            throw;
        }
    }

    // The totals' HTTP clients turn a failed request into "no value", which the coordinator reports as Empty.
    private static bool HasNothingToShow<TModel>(SnapshotRefreshResult<TModel> result) where TModel : class =>
        result.IsBlockingFailure || result.Outcome == SnapshotRefreshOutcome.Empty;

    private async Task LoadTotalTrackedMoneyAsync(int userId)
    {
        _totalTrackedMoneyLoadFailed = false;
        var result = await SnapshotStore.RefreshTotalTrackedMoneyAsync(userId, _totalTrackedMoneyGate,
            AdministrationUsersHttpClient.GetTrackedMoneySummary,
            onSnapshotPainted: ShowTotalTrackedMoney,
            onRefreshed: ShowTotalTrackedMoney);
        _totalTrackedMoneyLoadFailed = HasNothingToShow(result);
        StateHasChanged();
    }

    private Task ShowTotalTrackedMoney(AdminTotalTrackedMoneyCardModel model)
    {
        _totalTrackedMoney = model.Amount;
        _missingTrackedBonds = model.MissingBondNames;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task LoadUserCountAsync(int userId)
    {
        _userCountLoadFailed = false;
        var result = await SnapshotStore.RefreshUsersCountAsync(
            userId,
            _userCountGate,
            _userCountGate.Claim(),
            () => AdministrationUsersHttpClient.GetUsersCount(),
            onSnapshotPainted: ShowUserCount,
            onRefreshed: ShowUserCount);
        _userCountLoadFailed = HasNothingToShow(result);
        StateHasChanged();
    }

    private Task ShowUserCount(AdminUsersCountCardModel model)
    {
        _userCount = model.Count;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task LoadNewVisitorsTodayAsync(int userId)
    {
        _newVisitorsTodayLoadFailed = false;
        var result = await SnapshotStore.RefreshNewVisitorsTodayAsync(
            userId,
            DateTime.UtcNow.Date,
            _newVisitorsTodayGate,
            _newVisitorsTodayGate.Claim(),
            day => NewVisitorsHttpClient.GetVisit(day),
            onSnapshotPainted: ShowNewVisitorsToday,
            onRefreshed: ShowNewVisitorsToday);
        _newVisitorsTodayLoadFailed = HasNothingToShow(result);
        StateHasChanged();
    }

    private Task ShowNewVisitorsToday(AdminNewVisitorsTodayCardModel model)
    {
        _newVisitorsToday = model.Count;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task RefreshNewUsersAsync(string userId)
    {
        _newUsersLoadFailed = false;
        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<NewUsersSnapshot, List<ChartEntryModel>>
        {
            Key = $"new-users-chart-{userId}",
            Gate = _newUsersGate,
            ToModel = snapshot => snapshot.Entries,
            FetchAsync = async () => await AdministrationUsersHttpClient.GetNewUsersDaily(),
            ToSnapshot = model => new NewUsersSnapshot { Entries = model },
            OnSnapshotPainted = PaintNewUsersAsync,
            OnRefreshed = PaintNewUsersAsync,
        });

        _newUsersLoadFailed = result.IsBlockingFailure;
        if (_newUsersLoadFailed)
        {
            Logger.LogError(result.Error, "Error loading admin new users chart.");
            StateHasChanged();
        }
    }

    private Task PaintNewUsersAsync(List<ChartEntryModel> model)
    {
        _newUsers = model;
        // ApexCharts must rebuild its series when the rendered content changes.
        _newUsersChartVersion++;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private async Task RefreshDailyActiveUsersAsync(string userId)
    {
        _dailyActiveUsersLoadFailed = false;
        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<DailyActiveUsersSnapshot, List<ChartEntryModel>>
        {
            Key = $"daily-active-users-chart-{userId}",
            Gate = _dailyActiveUsersGate,
            ToModel = snapshot => snapshot.Entries,
            FetchAsync = async () => await AdministrationUsersHttpClient.GetDailyActiveUsers(),
            ToSnapshot = model => new DailyActiveUsersSnapshot { Entries = model },
            OnSnapshotPainted = PaintDailyActiveUsersAsync,
            OnRefreshed = PaintDailyActiveUsersAsync,
        });

        _dailyActiveUsersLoadFailed = result.IsBlockingFailure;
        if (_dailyActiveUsersLoadFailed)
        {
            Logger.LogError(result.Error, "Error loading admin daily active users chart.");
            StateHasChanged();
        }
    }

    private Task PaintDailyActiveUsersAsync(List<ChartEntryModel> model)
    {
        _dailyActiveUsers = model;
        // ApexCharts must rebuild its series when the rendered content changes.
        _dailyActiveUsersChartVersion++;
        StateHasChanged();
        return Task.CompletedTask;
    }
}