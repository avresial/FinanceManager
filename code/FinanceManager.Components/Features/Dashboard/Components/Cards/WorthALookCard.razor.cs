using FinanceManager.Components.Features.Alerts.HttpClients;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Insights.HttpClients;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

public partial class WorthALookCard : IAsyncDisposable
{
    [Parameter] public string Height { get; set; } = "390px";
    [Inject] public required ILoginService Login { get; set; }
    [Inject] public required ISettingsService Settings { get; set; }
    [Inject] public required FinancialAlertsHttpClient Alerts { get; set; }
    [Inject] public required FinancialInsightsHttpClient Insights { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator Coordinator { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<WorthALookCard> Logger { get; set; }

    private readonly RefreshVersionGate _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private WorthALookModel? _content;
    private (int User, int Currency)? _scope;
    private string _currency = "";
    private bool _failed;

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += OnMessagesChanged;
        return LoadAsync();
    }

    private void OnMessagesChanged() => _ = InvokeAsync(StateHasChanged);

    private async Task LoadAsync()
    {
        var version = _gate.Claim();
        _failed = false;
        try
        {
            var user = await Login.GetLoggedUser() ?? throw new InvalidOperationException("No signed-in user.");
            var currency = await Settings.GetCurrencyAsync();
            if (!_gate.IsCurrent(version)) return;
            if (_scope != (user.UserId, currency.Id)) _content = null;
            _scope = (user.UserId, currency.Id);
            _currency = currency.ShortName;
            var result = await Coordinator.RunAsync(new SnapshotRefreshRequest<WorthALookSnapshot, WorthALookModel>
            {
                Key = $"worth-a-look:v1:{user.UserId}:{currency.Id}",
                Gate = _gate,
                ClaimedVersion = version,
                ToModel = snapshot => snapshot.UserId == user.UserId && snapshot.CurrencyId == currency.Id
                    ? snapshot.Content : null,
                FetchAsync = async () =>
                {
                    var limits = Alerts.GetLimitsAsync(currency.Id, _lifetime.Token);
                    var notes = Insights.GetLatestAsync(3, _lifetime.Token);
                    await Task.WhenAll(limits, notes);
                    return new(await limits, await notes);
                },
                ToSnapshot = model => new() { UserId = user.UserId, CurrencyId = currency.Id, Content = model },
                OnSnapshotPainted = Show,
                OnRefreshed = Show
            });
            if (_gate.IsCurrent(version)) _failed = result.Outcome == SnapshotRefreshOutcome.Failed;
        }
        catch (Exception ex) when (_gate.IsCurrent(version))
        {
            Logger.LogError(ex, "Unable to load dashboard limits and notes");
            _failed = true;
        }
    }

    private Task Show(WorthALookModel model)
    {
        _content = model;
        return InvokeAsync(StateHasChanged);
    }

    public async ValueTask DisposeAsync()
    {
        Messages.Changed -= OnMessagesChanged;
        _gate.Claim();
        await _lifetime.CancelAsync();
        _lifetime.Dispose();
    }
}