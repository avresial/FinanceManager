using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.MoneyFlow.Models;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.MoneyFlow.Components;

public partial class CashFlowForecastPage : ComponentBase, IDisposable
{
    private CancellationTokenSource? _loadCancellationTokenSource;
    private ForecastTimeline? _timeline;
    private readonly RefreshVersionGate _gate = new();
    private string? _paintedKey;
    private int _horizonDays = CashFlowForecastHorizons.NinetyDays;
    private bool _isLoading = true;
    private bool _hasError;

    [Inject] public required CashFlowForecastHttpClient CashFlowForecastHttpClient { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required ILogger<CashFlowForecastPage> Logger { get; set; }

    protected override Task OnInitializedAsync() => LoadData();

    private async Task SelectHorizon(int horizonDays)
    {
        if (_horizonDays == horizonDays) return;
        _horizonDays = horizonDays;
        await LoadData();
    }

    private async Task LoadData()
    {
        var requestVersion = _gate.Claim();
        var horizonDays = _horizonDays;
        var cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = cancellationTokenSource.Token;
        var previousRequest = Interlocked.Exchange(ref _loadCancellationTokenSource, cancellationTokenSource);
        previousRequest?.Cancel();
        previousRequest?.Dispose();

        if (_timeline?.HorizonDays != horizonDays)
        {
            _timeline = null;
            _paintedKey = null;
        }
        _isLoading = _timeline is null;
        _hasError = false;

        try
        {
            var user = await LoginService.GetLoggedUser();
            if (!_gate.IsCurrent(requestVersion)) return;

            if (user is null)
            {
                _timeline = null;
                _paintedKey = null;
                return;
            }

            var currency = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(requestVersion)) return;

            var key = $"cash-flow-forecast-page:{user.UserId}:{currency.Id}:{horizonDays}";
            if (_paintedKey != key)
                _timeline = null;
            _isLoading = _timeline is null;

            var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<CashFlowForecastPageSnapshot, CashFlowForecastPageModel>
            {
                Key = key,
                Gate = _gate,
                ClaimedVersion = requestVersion,
                ToModel = snapshot => snapshot.UserId == user.UserId
                    && snapshot.CurrencyId == currency.Id
                    && snapshot.HorizonDays == horizonDays
                    && snapshot.Model?.Forecast is { HistoricalSeries: not null, ForecastSeries: not null, ExpectedTransactions: not null } forecast
                    && forecast.UserId == user.UserId
                    && forecast.CurrencyId == currency.Id
                    && forecast.HorizonDays == horizonDays
                    && ForecastTimeline.CanCreate(forecast)
                    && !string.IsNullOrWhiteSpace(snapshot.Model.Currency)
                    ? snapshot.Model
                    : null,
                FetchAsync = async () =>
                {
                    var forecast = await CashFlowForecastHttpClient.GetAsync(user.UserId, currency.Id, horizonDays, cancellationToken)
                        ?? throw new HttpRequestException("Cash-flow forecast response was empty.");
                    if (!ForecastTimeline.CanCreate(forecast))
                        throw new InvalidOperationException("Cash-flow forecast response has no balance for its first day.");
                    return new CashFlowForecastPageModel(forecast, currency.ShortName);
                },
                ToSnapshot = model => new CashFlowForecastPageSnapshot
                {
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    HorizonDays = horizonDays,
                    Model = model
                },
                OnSnapshotPainted = model => ShowData(model, key),
                OnSnapshotMissing = () =>
                {
                    _isLoading = _timeline is null;
                    StateHasChanged();
                    return Task.CompletedTask;
                },
                OnRefreshed = model => ShowData(model, key)
            });
            if (!_gate.IsCurrent(requestVersion)) return;

            if (result.Outcome == SnapshotRefreshOutcome.Failed)
            {
                _hasError = true;
                Logger.LogError(result.Error, "Unable to refresh cash flow forecast page.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!_gate.IsCurrent(requestVersion)) return;

            _hasError = true;
            Logger.LogError(ex, "Unable to load cash flow forecast page.");
        }
        finally
        {
            if (_gate.IsCurrent(requestVersion))
                _isLoading = false;

            if (ReferenceEquals(
                    Interlocked.CompareExchange(ref _loadCancellationTokenSource, null, cancellationTokenSource),
                    cancellationTokenSource))
            {
                cancellationTokenSource.Dispose();
            }
        }
    }

    private Task ShowData(CashFlowForecastPageModel model, string key)
    {
        _timeline = ForecastTimeline.Create(model.Forecast, DateOnly.FromDateTime(DateTimeProvider.UtcNow));
        _paintedKey = key;
        _isLoading = false;
        _hasError = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _gate.Claim();
        var request = Interlocked.Exchange(ref _loadCancellationTokenSource, null);
        request?.Cancel();
        request?.Dispose();
    }
}