using FinanceManager.Application.Identity.Users;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class SavingsRateCard : IDisposable
{
    private const int _horizonMonths = 12;

    internal DateTime AsOfDate { get; set; } = DateTime.UtcNow;

    private bool _isLoading;
    private bool _hasError;
    private Currency _currency = DefaultCurrency.PLN;
    private readonly RefreshVersionGate _gate = new();
    private CancellationTokenSource? _loadCts;
    private (int UserId, int CurrencyId, int Year, int Month)? _scope;
    private bool _hasDisplayedModel;

    private SavingsRate _currentMonth = new();
    private string _currentMonthName = string.Empty;

    // The months since the first salary within the horizon. Null when there is no earlier month to add to the current one.
    private SavingsRate? _period;
    private string _periodName = string.Empty;
    private bool _hasSalary;

    [Parameter] public string Height { get; set; } = "300px";

    [Inject] public required ILogger<SavingsRateCard> Logger { get; set; }
    [Inject] public required MoneyFlowHttpClient MoneyFlowHttpClient { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }

    protected override async Task OnInitializedAsync()
    {
        await LoadSavingsRatesAsync();
    }

    internal async Task LoadSavingsRatesAsync()
    {
        var version = _gate.Claim();
        CancelActiveLoad();
        var loadCts = new CancellationTokenSource();
        _loadCts = loadCts;
        var loadToken = loadCts.Token;
        var asOf = AsOfDate;
        var month = CalendarMonth.Of(asOf).FirstDay;
        _isLoading = !_hasDisplayedModel;
        if (_scope is { } knownScope && (knownScope.Year != month.Year || knownScope.Month != month.Month))
            ClearDisplayedModel();
        StateHasChanged();

        try
        {
            var user = await LoginService.GetLoggedUser();
            if (!_gate.IsCurrent(version)) return;
            if (user is null)
            {
                ClearDisplayedModel();
                _scope = null;
                _isLoading = false;
                _hasError = true;
                StateHasChanged();
                return;
            }
            var userId = user.UserId;

            if (_scope is { } current && (current.UserId != userId || current.Year != month.Year || current.Month != month.Month))
            {
                ClearDisplayedModel();
                StateHasChanged();
            }

            var resolvedCurrency = await SettingsService.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;
            var currency = resolvedCurrency with { };
            var currencyId = currency.Id;

            var scope = (userId, currencyId, month.Year, month.Month);
            var sameScope = _scope == scope && _hasDisplayedModel;
            if (_scope != scope)
            {
                ClearDisplayedModel();
                StateHasChanged();
            }
            _scope = scope;
            _currency = currency;

            var firstMonth = month.AddMonths(-(_horizonMonths - 1));
            // v2 retires snapshots saved before the months carried the invested amount.
            var key = $"savings-rate-card:v2:{userId}:{currencyId}:{_horizonMonths}";
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<SavingsRateCardSnapshot, SavingsRateCardModel>
            {
                Key = key,
                Gate = _gate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.SchemaVersion == SnapshotBase.CurrentSchemaVersion
                    && snapshot.UserId == userId && snapshot.CurrencyId == currencyId
                    && snapshot.HorizonMonths == _horizonMonths && snapshot.AsOfMonth == month
                    && IsExpectedMonths(snapshot.Model, firstMonth)
                    ? snapshot.Model : null,
                FetchAsync = async () => await FetchMonthlyRatesAsync(userId, currency, asOf, firstMonth, loadToken),
                ToSnapshot = model => new SavingsRateCardSnapshot
                {
                    SchemaVersion = SnapshotBase.CurrentSchemaVersion,
                    UserId = userId,
                    CurrencyId = currencyId,
                    HorizonMonths = _horizonMonths,
                    AsOfMonth = month,
                    AsOfDateTime = asOf,
                    Model = model,
                },
                ContentComparer = SavingsRateCardModelComparer.Instance,
                OnSnapshotPainted = model => ShowModel(model),
                OnSnapshotMissing = () =>
                {
                    if (!sameScope)
                    {
                        _isLoading = true;
                        StateHasChanged();
                    }
                    return Task.CompletedTask;
                },
                OnRefreshed = model => ShowModel(model),
            });
            if (!_gate.IsCurrent(version)) return;
            _isLoading = false;
            if (result.IsBlockingFailure && !_hasDisplayedModel)
            {
                _hasError = true;
                Logger.LogWarning("Could not load savings rates for the current scope.");
            }
            StateHasChanged();
        }
        catch (OperationCanceledException) when (!_gate.IsCurrent(version))
        {
            return;
        }
        catch (Exception ex)
        {
            if (!_gate.IsCurrent(version)) return;
            _isLoading = false;
            _hasError = !_hasDisplayedModel;
            Logger.LogError(ex, "Error while getting savings rate");
            StateHasChanged();
        }
    }

    private async Task<SavingsRateCardModel> FetchMonthlyRatesAsync(int userId, Currency currency, DateTime asOf, DateOnly firstMonth, CancellationToken cancellationToken)
    {
        var rangeStart = CalendarMonth.Of(firstMonth).Start();
        var lastMonthEnd = CalendarMonth.Of(firstMonth.AddMonths(_horizonMonths - 1)).EndInclusive();
        var rangeEnd = lastMonthEnd > asOf ? asOf : lastMonthEnd;
        var results = await MoneyFlowHttpClient.GetMonthlySavingsRate(userId, currency, rangeStart, rangeEnd, cancellationToken);
        var byMonth = results
            .GroupBy(rate => CalendarMonth.Of(rate.Start).FirstDay)
            .ToDictionary(group => group.Key, group => group.First());

        var months = Enumerable.Range(0, _horizonMonths).Select(offset =>
        {
            var month = firstMonth.AddMonths(offset);
            byMonth.TryGetValue(month, out var rate);
            // Rounded here, so the shown parts always add up to the shown salary.
            return new SavingsRateMonthModel(month, Round(rate?.Salary), Round(rate?.Spending), Round(rate?.Invested));
        }).ToArray();

        return new SavingsRateCardModel(months);
    }

    private static bool IsExpectedMonths(SavingsRateCardModel? model, DateOnly firstMonth) =>
        model?.Months is { Count: _horizonMonths } months
        && months.Select((rate, index) => rate is not null && rate.Month == firstMonth.AddMonths(index)).All(matches => matches);

    private static decimal Round(decimal? amount) => Math.Round(amount ?? 0m, 2, MidpointRounding.AwayFromZero);

    private Task ShowModel(SavingsRateCardModel model)
    {
        var current = model.Months[^1];
        _currentMonth = Sum([current]);
        _currentMonthName = $"{current.Month.ToString("MMMM", CultureInfo.InvariantCulture)} so far";

        // A month without a salary has nothing to split, so its spending must not count against the salary of other months.
        var salaryMonths = model.Months.Where(month => month.Salary > 0).ToList();
        _hasSalary = salaryMonths.Count > 0;
        var monthCount = _hasSalary ? model.Months.Count(month => month.Month >= salaryMonths[0].Month) : 0;
        _period = monthCount > 1 ? Sum(salaryMonths) : null;
        _periodName = $"Last {monthCount} months";

        _hasDisplayedModel = true;
        _isLoading = false;
        _hasError = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private static SavingsRate Sum(IReadOnlyCollection<SavingsRateMonthModel> months) => new()
    {
        Salary = months.Sum(month => month.Salary),
        Spending = months.Sum(month => month.Spending),
        Invested = months.Sum(month => month.Invested),
    };

    private void ClearDisplayedModel()
    {
        _hasDisplayedModel = false;
        _hasError = false;
        _isLoading = true;
    }

    private void CancelActiveLoad()
    {
        var previous = Interlocked.Exchange(ref _loadCts, null);
        if (previous is null) return;
        previous.Cancel();
        previous.Dispose();
    }

    public void Dispose()
    {
        _gate.Claim();
        CancelActiveLoad();
    }

    private sealed class SavingsRateCardModelComparer : IEqualityComparer<SavingsRateCardModel>
    {
        public static SavingsRateCardModelComparer Instance { get; } = new();

        public bool Equals(SavingsRateCardModel? x, SavingsRateCardModel? y) =>
            ReferenceEquals(x, y) || x is not null && y is not null && x.Months.SequenceEqual(y.Months);

        public int GetHashCode(SavingsRateCardModel obj)
        {
            var hash = new HashCode();
            foreach (var month in obj.Months) hash.Add(month);
            return hash.ToHashCode();
        }
    }
}