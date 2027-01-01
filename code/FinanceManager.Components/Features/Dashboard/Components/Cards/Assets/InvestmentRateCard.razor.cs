using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class InvestmentRateCard : IDisposable
{
    private const decimal _maximumRate = 3;

    [Parameter] public string Height { get; set; } = "390px";
    [Inject] public required ILogger<InvestmentRateCard> Logger { get; set; }
    [Inject] public required MoneyFlowHttpClient Client { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required ISettingsService Settings { get; set; }
    [Inject] public required ILoginService Login { get; set; }

    private readonly RefreshVersionGate _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private InvestmentRateCardModel? _model;
    private bool _loading = true;
    private string _currency = string.Empty;
    private int _selected = 11;

    protected override Task OnInitializedAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        _loading = true;
        var version = _gate.Claim();
        try
        {
            var user = await Login.GetLoggedUser();
            if (user is null || !_gate.IsCurrent(version)) return;
            var currency = await Settings.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;
            _currency = currency.ShortName;
            var now = DateTime.UtcNow;
            var first = CalendarMonth.Of(now).FirstDay.AddMonths(-11);
            var token = _lifetime.Token;
            await Coordinator.RunAsync(new SnapshotRefreshRequest<InvestmentRateCardSnapshot, InvestmentRateCardModel>
            {
                Key = $"salary-investment-rate:v1:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.SchemaVersion == SnapshotBase.CurrentSchemaVersion
                    && snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    && snapshot.Model is { Salaries.Length: 12, Invested.Length: 12, SkippedCurrencies: not null } model
                    && model.FirstMonth == first ? model : null,
                FetchAsync = async () => await FetchAsync(user.UserId, currency, first, now, token),
                ToSnapshot = model => new()
                {
                    SchemaVersion = SnapshotBase.CurrentSchemaVersion,
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    Model = model
                },
                ContentComparer = EqualityComparer<InvestmentRateCardModel>.Create((a, b) =>
                    ReferenceEquals(a, b) || a is not null && b is not null && a.FirstMonth == b.FirstMonth
                    && a.Salaries.SequenceEqual(b.Salaries) && a.Invested.SequenceEqual(b.Invested)
                    && a.SkippedCurrencies.SequenceEqual(b.SkippedCurrencies)),
                OnSnapshotPainted = Show,
                OnRefreshed = Show
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load the investment rate.");
        }
        finally
        {
            if (_gate.IsCurrent(version)) _loading = false;
        }
    }

    // Each part comes from the request of the card that shows the same number: What you keep for the salary, How much
    // you invest for the purchases. The investment rate endpoint leaves out bonds and does not convert the salary.
    private async Task<InvestmentRateCardModel> FetchAsync(int userId, Currency currency, DateOnly first, DateTime now, CancellationToken token)
    {
        var salaryRequest = Client.GetMonthlySavingsRate(userId, currency, CalendarMonth.Of(first).Start(), now, token);
        var investingRequest = Client.GetMonthlyInvesting(userId, currency.Id, token);
        await Task.WhenAll(salaryRequest, investingRequest);

        var investing = await investingRequest;
        var salaries = (await salaryRequest).ToDictionary(rate => CalendarMonth.Of(rate.Start).FirstDay, rate => rate.Salary);
        return new(investing.FirstMonth,
            [.. Enumerable.Range(0, investing.Amounts.Length).Select(index => salaries.GetValueOrDefault(investing.FirstMonth.AddMonths(index)))],
            investing.Amounts, investing.SkippedCurrencies);
    }

    private Task Show(InvestmentRateCardModel model)
    {
        _model = model;
        _loading = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private string Describe(int index) => _model?.Rate(index) is decimal rate ? Percent(rate) : "no salary, so no rate";

    private static string Percent(decimal rate) => $"{MoneyFormatter.FormatNumber(rate * 100)}%";

    private static string Compact(decimal rate) => rate switch
    {
        > _maximumRate => ">300%",
        < -_maximumRate => "<-300%",
        _ => rate.ToString("0%", CultureInfo.InvariantCulture)
    };

    public void Dispose()
    {
        _gate.Claim();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}