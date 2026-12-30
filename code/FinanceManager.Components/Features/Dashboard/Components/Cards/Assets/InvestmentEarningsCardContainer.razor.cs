using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class InvestmentEarningsCardContainer
{
    private readonly RefreshVersionGate _gate = new();
    private InvestmentEarningsCardModel? _model;
    private (int UserId, int CurrencyId)? _paintedOwner;
    private Currency _currency = DefaultCurrency.PLN;
    private bool _isLoading;
    private bool _hasError;

    [Parameter] public DateTime StartDateTime { get; set; }
    [Parameter] public DateTime EndDateTime { get; set; } = DateTime.UtcNow;
    [Parameter] public string Height { get; set; } = DashboardCardGrid.CardHeight;

    // Reports whether a reload for the selected range is in flight, so the page can show the refresh indicator.
    [Parameter] public EventCallback<bool> RefreshingChanged { get; set; }

    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required AssetsHttpClient AssetsHttpClient { get; set; }
    [Inject] public required AssetsPageCardsRequestCoordinator AssetsRequests { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILogger<InvestmentEarningsCardContainer> Logger { get; set; }

    protected override Task OnParametersSetAsync() => Reload();

    private async Task Reload()
    {
        var version = _gate.Claim();
        var start = StartDateTime.Date;
        var end = EndDateTime;
        _isLoading = _model is null;
        _hasError = false;
        try
        {
            await RefreshingChanged.InvokeAsync(true);
            var user = await LoginService.GetLoggedUser();
            var currency = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;

            (int UserId, int CurrencyId)? owner = user is null ? null : (user.UserId, currency.Id);
            if (_paintedOwner != owner)
            {
                _model = null;
                _paintedOwner = null;
            }
            if (user is null) return;

            _isLoading = _model is null;
            _currency = currency;
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<InvestmentEarningsCardSnapshot, InvestmentEarningsCardModel>
            {
                Key = $"investment-earnings:v1:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    && snapshot.StartDateTime == start && snapshot.EndDateTime.Date == end.Date ? snapshot.Model : null,
                FetchAsync = async () => await FetchAsync(user.UserId, currency, start, end),
                ToSnapshot = model => new InvestmentEarningsCardSnapshot
                {
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    StartDateTime = start,
                    EndDateTime = end,
                    Model = model,
                    FetchedAtUtc = DateTime.UtcNow,
                },
                OnSnapshotPainted = Paint,
                OnRefreshed = Paint,
            });
            if (_gate.IsCurrent(version)) _hasError = result.Error is not null;

            Task Paint(InvestmentEarningsCardModel model)
            {
                _model = model;
                _paintedOwner = owner;
                _isLoading = false;
                return InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception exception)
        {
            if (_gate.IsCurrent(version))
            {
                _hasError = true;
                Logger.LogError(exception, "Could not load investment earnings");
            }
        }
        finally
        {
            if (_gate.IsCurrent(version))
            {
                _isLoading = false;
                await RefreshingChanged.InvokeAsync(false);
            }
        }
    }

    private async Task<InvestmentEarningsCardModel> FetchAsync(int userId, Currency currency, DateTime start, DateTime end)
    {
        var attribution = AssetsRequests.GetFreshAttributionAsync(new()
        {
            UserId = userId,
            CurrencyId = currency.Id,
            StartDateTime = start,
            EndDateTime = end,
        });
        var periodReturn = GetOptionalAsync(AssetsHttpClient.GetTimeWeightedReturn(userId, currency, start, end));
        var yearlyReturn = InvestmentEarningsCardModel.ShowsYearlyReturn(start, end)
            ? GetOptionalAsync(AssetsHttpClient.GetMoneyWeightedReturn(userId, currency, start, end))
            : Task.FromResult<MoneyWeightedReturnResult?>(null);
        return InvestmentEarningsCardModel.FromResults(await attribution, await periodReturn, await yearlyReturn);
    }

    // The earnings are worth showing without the return, so a failed return does not fail the card.
    private async Task<T?> GetOptionalAsync<T>(Task<T> request) where T : class
    {
        try
        {
            return await request;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Could not load {Result} for the investment earnings card", typeof(T).Name);
            return null;
        }
    }
}