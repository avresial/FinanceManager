using FinanceManager.Components.Features.Dashboard.HttpClients;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components;

public partial class Dashboard : ComponentBase
{
    private const int _third = 4;
    private const int _half = 6;
    private const int _full = 12;

    // Default order and large-screen widths (preferred, max) of every card. Time-series charts
    // read well wide; distribution, list and summary cards are capped at half width so they are
    // never stretched. See DashboardCardLayout for how the visible cards fill rows. The widths after them
    // are the ones a user can choose instead.
    private static readonly DashboardGridCard[] _cards =
    [
        Card(DashboardCards.NetWorth, _full, _full, DashboardCardWidths.HalfToFull, DashboardCardPreview.Area),
        Card(DashboardCards.NetCashFlow, _half, _full, DashboardCardWidths.HalfToFull, DashboardCardPreview.Area),
        Card(DashboardCards.SavingsRate, _half, _half, DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Bars),
        Card(DashboardCards.CashFlowForecast, _third, _half, DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Area),
        Card(DashboardCards.ClosingBalance, _half, _full, DashboardCardWidths.HalfToFull, DashboardCardPreview.Area),
        Card(DashboardCards.Labels, _third, _half, DashboardCardWidths.ThirdHalfOrFull, DashboardCardPreview.List),
        Card(DashboardCards.Assets, _third, _half, DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Donut),
        Card(DashboardCards.Liabilities, _third, _half, DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.Donut),
        Card(DashboardCards.Expenses, _third, _half, DashboardCardWidths.ThirdToTwoThirds, DashboardCardPreview.Donut),
        Card(DashboardCards.Insights, _third, _half, DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.List),
        Card(DashboardCards.FinancialAlerts, _third, _half, DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.List),
        Card(DashboardCards.RecurringTransactions, _third, _half, DashboardCardWidths.ThirdOrHalf, DashboardCardPreview.List),
        Card(DashboardCards.TransactionLog, _full, _full, DashboardCardWidths.ThirdToFull, DashboardCardPreview.List),
    ];

    // Cards that render figures for the selected date range; only these show the refresh indicator.
    private static readonly HashSet<string> _rangeDependentCards =
    [
        DashboardCards.NetWorth,
        DashboardCards.NetCashFlow,
        DashboardCards.ClosingBalance,
        DashboardCards.Labels,
        DashboardCards.Assets,
        DashboardCards.Liabilities,
        DashboardCards.Expenses,
    ];

    private DashboardOverviewDto? _overview;
    private DateTime _defaultFallbackEnd;
    private bool _isLoading = true;
    private bool _hasError;

    // The date range that the currently-held _overview was loaded for. Cards render
    // these (via DisplayStartDate/DisplayEndDate) rather than the live selection so
    // the displayed period label always matches the displayed amounts, even mid-reload.
    private DateTime _overviewStart;
    private DateTime _overviewEnd;

    // Guards against a slower, earlier reload overwriting a newer date selection:
    // every LoadOverview claims an incrementing version and only commits its result
    // if it is still the latest in-flight request.
    private readonly RefreshVersionGate _overviewGate = new();

    // True while the latest claimed request is running. Only the latest request clears it, so a
    // superseded response can never hide the indicator of the newer one.
    private bool _isRequestInFlight;

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; } = DateTime.UtcNow;

    // Dates handed to the cards: while an overview is held they track that overview's
    // range so amounts and period labels stay paired during a reload; with no overview
    // (first paint / self-load fallback) they fall back to the live selection.
    private DateTime DisplayStartDate => _overview is null ? StartDate : _overviewStart;
    private DateTime DisplayEndDate => _overview is not null ? _overviewEnd
        : IsOpeningRange ? _defaultFallbackEnd : EndDate;
    private bool IsOpeningRange => StartDate.Kind == DateTimeKind.Utc && EndDate.Kind == DateTimeKind.Utc
        && (StartDate, EndDate) == DateRangeHelper.GetDefaultDashboardRange(_defaultFallbackEnd);

    // The user asked for a range other than the one the held overview shows and that data is still on
    // its way. Compared by day: a picked range ends at "now" (or end of day), and a snapshot from an
    // earlier visit today can carry another time of day without changing what the user sees.
    private bool IsRefreshing => _isRequestInFlight && ShowsDifferentRange;

    // The held overview covers another period than the one requested (loading it, or it failed to load).
    private bool ShowsDifferentRange => _overview is not null
        && (StartDate.Date != _overviewStart.Date || EndDate.Date != _overviewEnd.Date);

    private static DashboardGridCard Card(string id, int preferredSpan, int maxSpan,
        IReadOnlyList<DashboardCardWidth> widths, DashboardCardPreview preview) =>
        new(id, DashboardCards.All.Single(card => card.Id == id).Title, new(preferredSpan, maxSpan), widths, preview);

    private static bool IsRangeDependent(string cardId) => _rangeDependentCards.Contains(cardId);

    [Inject] public required DashboardHttpClient DashboardHttpClient { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    // Card-specific models mapped from the single overview response. They are null
    // until the first load resolves (and when the overview is unavailable), in which
    // case the cards fall back to their existing standalone self-loading behavior.
    // Mapped once per overview (see SetOverview) rather than on every render, so a dashboard
    // re-render that does not change the data hands each card the same model instance and the
    // card can skip re-processing its chart.
    private TimeSeriesCardModel? NetWorthModel { get; set; }
    private TimeSeriesCardModel? NetCashFlowModel { get; set; }
    private TimeSeriesCardModel? ClosingBalanceModel { get; set; }
    private DistributionCardModel? LiabilitiesModel { get; set; }
    private LabelSpendingModel? LabelsModel { get; set; }
    private DistributionCardModel? AssetsModel { get; set; }
    private NameValueListCardModel? ExpenseModel { get; set; }

    protected override async Task OnInitializedAsync()
    {
        // A rolling last-31-days window rather than the current calendar month, so charts always have
        // ~a month of history — the current-month range is nearly empty on the 1st. #685
        // Same window as the Assets and Liabilities pages (#700), but ending at the end of today so
        // later-timed entries posted today count and the range is stable within the day. #1120
        // Standalone endpoints use exact timestamps if the initial aggregate request fails.
        _defaultFallbackEnd = DateTime.UtcNow;
        var (Start, End) = DateRangeHelper.GetDefaultDashboardRange(_defaultFallbackEnd);
        StartDate = Start;
        EndDate = End;

        await LoadOverview();
    }

    private bool IsAutoHiddenWhenEmpty(string cardId) =>
        _overview is not null && DashboardCardVisibilityRules.IsAutoHiddenWhenEmpty(cardId, _overview);

    // DashboardDatePicker exposes a synchronous Action callback, so kick off the
    // reload without awaiting; LoadOverview owns its own state and error handling.
    public void DateChanged((DateTime Start, DateTime End) changed)
    {
        StartDate = changed.Start;
        EndDate = changed.End;
        _ = LoadOverview();
    }

    // Stale-while-revalidate: paint the stored snapshot, always re-fetch, and only repaint and
    // re-persist when the fresh overview differs. SnapshotRefreshCoordinator owns that workflow —
    // see docs/architecture/concepts/ui-snapshots.md.
    private async Task LoadOverview()
    {
        // Claimed here rather than inside the coordinator so the same version also guards the
        // logged-out branch below, which commits state before the run starts.
        var requestVersion = _overviewGate.Claim();
        var startDate = StartDate;
        var endDate = EndDate;

        _hasError = false;
        _isRequestInFlight = true;
        StateHasChanged();

        try
        {
            await RefreshOverviewAsync(requestVersion, startDate, endDate);
        }
        finally
        {
            // A superseded run leaves the flag alone: the newer run owns it now.
            if (_overviewGate.IsCurrent(requestVersion))
            {
                _isRequestInFlight = false;
                StateHasChanged();
            }
        }
    }

    private async Task RefreshOverviewAsync(int requestVersion, DateTime startDate, DateTime endDate)
    {
        var user = await LoginService.GetLoggedUser();
        if (user is null)
        {
            if (_overviewGate.IsCurrent(requestVersion))
            {
                SetOverview(null);
                _isLoading = false;
                StateHasChanged();
            }
            return;
        }

        var currency = await SettingsService.GetCurrencyAsync();

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<DashboardOverviewSnapshot, DashboardOverviewDto>
        {
            Key = BuildSnapshotKey(user.UserId, currency.Id),
            Gate = _overviewGate,
            ClaimedVersion = requestVersion,
            ToModel = snapshot => snapshot.ToDto(),
            FetchAsync = () => DashboardHttpClient.GetOverview(user.UserId, currency.Id, startDate, endDate),
            ToSnapshot = DashboardOverviewSnapshot.FromDto,

            // The snapshot renders the range it was captured for; fresh data renders the requested one.
            OnSnapshotPainted = overview => ShowOverview(overview, overview.StartDate, overview.EndDate),
            OnSnapshotMissing = () =>
            {
                _isLoading = true;
                StateHasChanged();
                return Task.CompletedTask;
            },
            OnRefreshed = overview => ShowOverview(overview, startDate, endDate),
        });

        if (!_overviewGate.IsCurrent(requestVersion))
            return;

        // A failed refresh never discards an overview that is already on screen (painted from the
        // snapshot or held from an earlier load): the old data and its period labels stay, and the
        // alert tells the user the requested range did not load and offers Retry. With nothing on
        // screen the same flag is the blocking error state.
        _hasError = result.Outcome == SnapshotRefreshOutcome.Failed;

        _isLoading = false;
        StateHasChanged();
    }

    private Task ShowOverview(DashboardOverviewDto overview, DateTime start, DateTime end)
    {
        SetOverview(overview);
        _overviewStart = start;
        _overviewEnd = end;
        _isLoading = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    // The only place _overview changes, so the card models always match it. The models share the
    // overview's lists; the cards copy them before transforming, so neither side mutates the other.
    private void SetOverview(DashboardOverviewDto? overview)
    {
        if (overview is null)
            NetWorthModel = null;
        else if (_overview is null || _overview.UserId != overview.UserId || _overview.CurrencyId != overview.CurrencyId
            || !SameNetWorthSeries(_overview, overview))
            NetWorthModel = new(overview.NetWorthSeries) { SkippedCurrencies = overview.NetWorthSkippedCurrencies };

        _overview = overview;
        NetCashFlowModel = overview is null ? null : new(overview.NetCashFlowSeries)
        {
            SkippedCurrencies = overview.NetCashFlowSkippedCurrencies,
        };
        ClosingBalanceModel = overview is null ? null : new(overview.ClosingBalanceSeries)
        {
            SkippedCurrencies = overview.ClosingBalanceSkippedCurrencies,
        };
        LiabilitiesModel = overview is null ? null : new(overview.LiabilitiesPerType, overview.LiabilitiesPerPosition);
        LabelsModel = overview is null ? null : new(overview.LabelsValue, overview.LabelsSkippedCurrencies);
        AssetsModel = overview is null ? null : new(overview.AssetsPerType, overview.AssetsPerPosition);
        ExpenseModel = overview is null ? null : new(overview.ExpenseDistribution);
    }

    private static bool SameNetWorthSeries(DashboardOverviewDto previous, DashboardOverviewDto current)
    {
        if (!previous.NetWorthSkippedCurrencies.SequenceEqual(current.NetWorthSkippedCurrencies)) return false;
        var left = previous.NetWorthSeries;
        var right = current.NetWorthSeries;
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (left[i].DateTime != right[i].DateTime || left[i].Value != right[i].Value || left[i].Name != right[i].Name || left[i].IsPriced != right[i].IsPriced ||
                !left[i].MissingBonds.SequenceEqual(right[i].MissingBonds))
                return false;
        }
        return true;
    }

    // Per-user key with no date component, so a single snapshot per user is overwritten each save.
    // The key is currency-scoped so a snapshot saved before a preferred-currency change is never
    // painted with the new currency's labels.
    private static string BuildSnapshotKey(int userId, int currencyId) => $"dashboard-overview:v5:{userId}:{currencyId}";

}