using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class NetCashFlowOverviewCard
{
    private readonly RefreshVersionGate _gate = new();
    private string _currency = "PLN";
    private decimal? _totalNetCashFlow;
    private List<TimeSeriesModel> _series = [];
    private IReadOnlyList<string> _skippedCurrencies = [];
    private bool _isLoading = true;
    private bool _hasError;

    [Parameter] public string Height { get; set; } = "300px";
    [Parameter] public DateTime StartDateTime { get; set; }
    [Parameter] public DateTime EndDateTime { get; set; } = DateTime.UtcNow;

    // When the dashboard supplies a prepared model the card renders it directly;
    // otherwise it self-loads, painting the last snapshot while it always refetches.
    [Parameter] public TimeSeriesCardModel? Model { get; set; }

    [Inject] public required ILogger<NetCashFlowOverviewCard> Logger { get; set; }
    [Inject] public required DashboardOverviewCardsCacheService DashboardOverviewCardsCacheService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }

    // The hero shows the period total, so the caption frames it as a range sum rather
    // than a single point (which the hover state already covers). Same range text as the
    // dashboard date picker; U+00B7 is a middle dot, kept as a code point for pure-ASCII source.
    private string PeriodCaption => $"Total {(char)0x00B7} {DateFormatter.FormatRange(StartDateTime, EndDateTime)}";

    protected override Task OnParametersSetAsync() => Reload();

    private async Task Reload()
    {
        // Claimed first on both paths so a parent-supplied model supersedes any in-flight self-load.
        var version = _gate.Claim();
        if (Model is not null)
        {
            var model = Model;
            var supplied = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;
            _currency = supplied.ShortName;
            SetSeries(model.Series, model.SkippedCurrencies);
            _hasError = false;
            _isLoading = false;
            return;
        }

        var start = StartDateTime.Date;
        var end = EndDateTime;
        try
        {
            var user = await LoginService.GetLoggedUser();
            if (!_gate.IsCurrent(version)) return;
            var currency = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;
            _currency = currency.ShortName;
            if (user is null)
            {
                SetSeries([]);
                _totalNetCashFlow = null;
                _hasError = false;
                _isLoading = false;
                return;
            }

            _hasError = false;
            var context = new DashboardOverviewCardsRefreshContext
            {
                UserId = user.UserId,
                CurrencyId = currency.Id,
                StartDateTime = start,
                EndDateTime = end,
            };
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<NetCashFlowSnapshot, TimeSeriesCardModel>
            {
                Key = $"net-cash-flow:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                // The range is metadata: never show old amounts under a different range.
                ToModel = snapshot => snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    && snapshot.StartDate == start && snapshot.EndDate.Date == end.Date
                    ? new TimeSeriesCardModel(snapshot.Series) { SkippedCurrencies = snapshot.SkippedCurrencies } : null,
                FetchAsync = async () =>
                {
                    var fresh = await DashboardOverviewCardsCacheService.GetFreshAsync(context);
                    return new TimeSeriesCardModel(ToRenderedSeries(fresh.NetCashFlowSeries))
                    {
                        SkippedCurrencies = fresh.NetCashFlowSkippedCurrencies,
                    };
                },
                ToSnapshot = model => new NetCashFlowSnapshot
                {
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    StartDate = start,
                    EndDate = end,
                    Series = [.. model.Series],
                    SkippedCurrencies = [.. model.SkippedCurrencies],
                },
                OnSnapshotPainted = ShowData,
                OnSnapshotMissing = () =>
                {
                    SetSeries([]);
                    _totalNetCashFlow = null;
                    _isLoading = true;
                    StateHasChanged();
                    return Task.CompletedTask;
                },
                OnRefreshed = ShowData,
            });
            if (!_gate.IsCurrent(version)) return;
            _hasError = result.IsBlockingFailure;
            _isLoading = false;
        }
        catch (Exception ex)
        {
            if (!_gate.IsCurrent(version)) return;
            SetSeries([]);
            _totalNetCashFlow = null;
            _hasError = true;
            _isLoading = false;
            Logger.LogError(ex, "Error while getting net cash flow");
        }
    }

    private Task ShowData(TimeSeriesCardModel model)
    {
        SetSeries(model.Series, model.SkippedCurrencies);
        _isLoading = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    // The total is derived from the rendered series so painting a snapshot or a refresh keeps both in step.
    private void SetSeries(IEnumerable<TimeSeriesModel> series, IReadOnlyList<string>? skippedCurrencies = null)
    {
        _series = ToRenderedSeries(series);
        _skippedCurrencies = skippedCurrencies ?? [];
        _totalNetCashFlow = Math.Round(_series.Sum(x => x.Value), 2);
    }

    private static List<TimeSeriesModel> ToRenderedSeries(IEnumerable<TimeSeriesModel> series) =>
        [.. series.OrderBy(x => x.DateTime).Select(x => new TimeSeriesModel(x.DateTime, Math.Round(x.Value, 2)))];
}