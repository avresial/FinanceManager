using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.FeeDrag.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class FeeDragCard : IDisposable
{
    private bool _isLoading;
    private bool _hasError;
    private Currency _currency = DefaultCurrency.PLN;
    private DateTime? _lastRequestedAsOfDate;
    private readonly RefreshVersionGate _gate = new();
    private CancellationTokenSource? _loadCancellationTokenSource;

    private FeeDragCardModel? _model;

    internal FeeDragCardModel? Model => _model;

    [Parameter] public string Height { get; set; } = DashboardCardGrid.CardHeight;
    [Parameter] public DateTime AsOfDate { get; set; } = DateTime.UtcNow;

    [Inject] public required ILogger<FeeDragCard> Logger { get; set; }
    [Inject] public required AssetsHttpClient AssetsHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }

    private bool ShowsFunds => _model is { Funds.Count: > 0 };

    private bool HasKnownFee => _model!.Funds.Any(fund => fund.HasKnownCost);

    private string Note
    {
        get
        {
            var unpriced = _model!.Funds.Count(fund => fund.PriceMissing);
            var unknown = _model.Funds.Count(fund => !fund.PriceMissing && fund.ExpenseRatio is null);
            var note = HasKnownFee ? $"At a fixed {FeeDragCardModel.YearlyGrowth * 100m:0}% growth a year." : string.Empty;
            if (unpriced > 0)
                note += $" Leaves out {unpriced} fund{(unpriced == 1 ? "" : "s")} with no price.";
            if (unknown > 0 && (HasKnownFee || unpriced > 0))
                note += $" Leaves out {unknown} fund{(unknown == 1 ? "" : "s")} with no known fee.";

            return $"{note} Broker fees are not counted.".TrimStart();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_lastRequestedAsOfDate == AsOfDate)
            return;

        _lastRequestedAsOfDate = AsOfDate;
        await LoadFeeDragDataAsync();
    }

    internal async Task LoadFeeDragDataAsync()
    {
        var version = _gate.Claim();
        _loadCancellationTokenSource?.Cancel();
        var cancellationTokenSource = new CancellationTokenSource();
        _loadCancellationTokenSource = cancellationTokenSource;
        var asOfDate = AsOfDate;

        _hasError = false;
        _isLoading = _model is null;

        try
        {
            var user = await LoginService.GetLoggedUser();
            if (!_gate.IsCurrent(version))
                return;

            if (user is null)
            {
                _model = null;
                _isLoading = false;
                return;
            }

            var currency = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(version))
                return;

            _currency = currency;
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<FeeDragSnapshot, FeeDragCardModel>
            {
                Key = $"fee-drag:v2:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                // The as-of date is metadata: never show an old analysis under a different date.
                ToModel = snapshot => snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    && snapshot.AsOfDate.Date == asOfDate.Date
                    ? snapshot.Model : null,
                FetchAsync = async () =>
                {
                    var analysis = await AssetsHttpClient.GetFeeDragAnalysis(
                        user.UserId,
                        currency,
                        asOfDate,
                        FeeDragCardModel.YearlyGrowth,
                        cancellationTokenSource.Token);
                    return analysis is null ? null : FeeDragCardModel.From(analysis);
                },
                ToSnapshot = model => new FeeDragSnapshot
                {
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    AsOfDate = asOfDate,
                    Model = model,
                },
                OnSnapshotPainted = ShowModel,
                OnSnapshotMissing = () =>
                {
                    _model = null;
                    _isLoading = true;
                    return InvokeAsync(StateHasChanged);
                },
                OnRefreshed = ShowModel,
            });

            if (!_gate.IsCurrent(version))
                return;

            _hasError = result.IsBlockingFailure;
            _isLoading = false;
        }
        catch (Exception exception)
        {
            if (!_gate.IsCurrent(version))
                return;

            _model = null;
            _hasError = true;
            _isLoading = false;
            Logger.LogError(exception, "Error loading fund fees");
        }
    }

    public void Dispose()
    {
        // Supersede any in-flight run so it cannot render into a disposed component.
        _gate.Claim();
        _loadCancellationTokenSource?.Cancel();
        _loadCancellationTokenSource = null;
    }

    private Task ShowModel(FeeDragCardModel model)
    {
        _model = model;
        _isLoading = false;
        return InvokeAsync(StateHasChanged);
    }

    private static string Describe(FeeDragFundModel fund) => fund.ExpenseRatio is decimal ratio
        ? $"{fund.Ticker} · {FormatPercentage(ratio)} a year"
        : fund.Ticker;

    // The bars share one scale: the most expensive fund fills it.
    private string BarStyle(FeeDragFundModel fund)
    {
        var highest = _model!.Funds.Max(x => x.AnnualFee);
        var share = highest <= 0m ? 0m : fund.AnnualFee / highest * 100m;
        return $"width:{share.ToString("0.###", CultureInfo.InvariantCulture)}%";
    }

    internal static string FormatPercentage(decimal value) => $"{(value * 100m).ToString("0.00", CultureInfo.InvariantCulture)}%";
}