using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using System.Globalization;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;

public partial class MonthlyInvestingCard : IDisposable
{
    [Parameter] public string Height { get; set; } = "390px";
    [Inject] public required ILogger<MonthlyInvestingCard> Logger { get; set; }
    [Inject] public required MoneyFlowHttpClient Client { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required ISettingsService Settings { get; set; }
    [Inject] public required ILoginService Login { get; set; }

    private readonly RefreshVersionGate _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private MonthlyInvesting? _model;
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
            var first = CalendarMonth.Of(DateTime.UtcNow).FirstDay.AddMonths(-11);
            var token = _lifetime.Token;
            await Coordinator.RunAsync(new SnapshotRefreshRequest<MonthlyInvestingSnapshot, MonthlyInvesting>
            {
                Key = $"monthly-investing:v1:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.SchemaVersion == SnapshotBase.CurrentSchemaVersion
                    && snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    && snapshot.Model is { Amounts.Length: 12, SkippedCurrencies: not null } model
                    && model.FirstMonth == first ? model : null,
                FetchAsync = async () => await Client.GetMonthlyInvesting(user.UserId, currency.Id, token),
                ToSnapshot = model => new()
                {
                    SchemaVersion = SnapshotBase.CurrentSchemaVersion,
                    UserId = user.UserId,
                    CurrencyId = currency.Id,
                    Model = model
                },
                ContentComparer = EqualityComparer<MonthlyInvesting>.Create((a, b) =>
                    ReferenceEquals(a, b) || a is not null && b is not null && a.FirstMonth == b.FirstMonth
                    && a.MonthsAveraged == b.MonthsAveraged && a.Streak == b.Streak
                    && a.Amounts.SequenceEqual(b.Amounts) && a.SkippedCurrencies.SequenceEqual(b.SkippedCurrencies)),
                OnSnapshotPainted = Show,
                OnRefreshed = Show
            });
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not load monthly investing.");
        }
        finally
        {
            if (_gate.IsCurrent(version)) _loading = false;
        }
    }

    private Task Show(MonthlyInvesting model)
    {
        _model = model;
        _loading = false;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private static string Compact(decimal amount)
    {
        var (scale, suffix) = Math.Abs(amount) switch
        {
            >= 999950000 => (1000000000m, "b"),
            >= 999950 => (1000000m, "m"),
            >= 999.5m => (1000m, "k"),
            _ => (1m, "")
        };
        return (amount / scale).ToString(scale == 1 || Math.Abs(amount / scale) >= 10 ? "0" : "0.#", CultureInfo.InvariantCulture) + suffix;
    }

    public void Dispose()
    {
        _gate.Claim();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}