using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Features.Alerts.HttpClients;
using FinanceManager.Components.Features.Alerts.Models;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Alerts.Components;

/// <summary>
/// The list of alerts and, beside or above it, the card of one alert. The address says which one is open (<c>?alert=</c> with its
/// id, or <c>new</c>), so Back closes the card. It is a query and not a part of the path because the router scrolls to the top for
/// every new path, and nothing in the list may move.
/// </summary>
public partial class AlertsPage : ComponentBase, IAsyncDisposable
{
    private enum RefreshResult
    {
        Fresh,
        Failed,
        /// <summary>A newer refresh took over, or the page was left.</summary>
        Replaced
    }

    private const string _route = "Alerts";
    private const string _newAlert = "new";
    // Kept with the history entry of an alert that was opened from the list: Back leads to the list.
    private const string _openedFromList = "opened-from-list";
    private const string _editSpot = "edit";
    private const string _headingSpot = "heading";
    private const string _newSpot = "alert-new";

    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private DotNetObjectReference<AlertsPage>? _self;
    private IJSObjectReference? _script;
    private bool _isAttaching;
    private bool _isDisposed;
    // What the script does once the page shows the change.
    private readonly Queue<(string Function, object?[] Args)> _afterRender = [];

    // What the server has; null until the first answer. The page shows Listed.
    private List<FinancialAlertDto>? _alerts;
    private readonly Dictionary<Guid, AlertEvaluationOutcome> _outcomes = [];
    private readonly RefreshVersionGate _refreshGate = new();
    private bool _isRefreshing;
    private bool _hasLoadError;
    private int? _userId;

    // The key is the id of the open alert, or "new". What is shown stays while the card slides out.
    private string? _openKey;
    private string? _shownKey;
    private FinancialAlertDto? _shown;
    private bool _isClosing;
    private string? _focusAfterClosing;

    private bool _isEditing;
    private AlertFormModel _form = new();
    private AlertFormModel? _savingForm;
    private AlertFormErrors _formErrors = AlertFormErrors.None;
    private string? _formProblem;

    private readonly HashSet<Guid> _busy = [];
    private IReadOnlyList<AlertTransactionReference>? _allMatches;
    private Guid? _loadingMatchesOf;
    private bool _hasMatchesError;
    // Told when the alerts could not be checked, and out of date after the next check that works.
    private StatusMessage? _checkProblem;

    // The catalog resolves codes and tells whether a stored id exists; the options are what the form offers.
    private List<Currency> _currencies = [];
    private List<Currency> _currencyOptions = [];
    private IReadOnlySet<int>? _knownCurrencyIds;
    private IReadOnlyList<string> _ownedCurrencyCodes = [];
    private Currency? _preferredCurrency;
    private bool _isLoadingCurrencies;
    private bool _hasCurrencyError;

    [SupplyParameterFromQuery(Name = "alert")] public string? Alert { get; set; }

    [Inject] public required FinancialAlertsHttpClient HttpClient { get; set; }
    [Inject] public required ILogger<AlertsPage> Logger { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required ISnapshotService SnapshotService { get; set; }
    [Inject] public required CurrencyHttpClient CurrencyHttpClient { get; set; }
    [Inject] public required TransactionLogHttpClient TransactionLogHttpClient { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }

    private Guid? OpenId => _openKey is null ? null : _shown?.Id;

    // Without any alert the page says so in place of the list and its buttons.
    private bool HasTools => _alerts is null ? !_hasLoadError : Listed is { Count: > 0 };

    // An alert the user deleted is still on the server for as long as that can be undone.
    private List<FinancialAlertDto>? Listed => _alerts?.FindAll(alert => !Messages.IsDeleted(AlertPresentation.KeyOf(alert.Id)));

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += ShowListed;
        return Task.WhenAll(RefreshAsync(), LoadFormOptionsAsync());
    }

    // An alert comes back after Undo, and when it could not be deleted.
    private void ShowListed() => _ = InvokeAsync(StateHasChanged);

    protected override void OnParametersSet()
    {
        _isClosing = false;
        ShowOpenAlert();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isAttaching && _script is null) return;
        if (!_isAttaching)
        {
            _isAttaching = true;
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Alerts/Components/AlertsPage.razor.js");
            if (module is null || _isDisposed) return;
            _self = DotNetObjectReference.Create(this);
            _script = await module.InvokeAsync<IJSObjectReference>("attach", _root, _self);
            // The page was left while the script attached itself.
            if (_isDisposed) await DetachAsync();
        }

        while (!_isDisposed && _script is not null && _afterRender.TryDequeue(out var call)) await _script.InvokeVoidAsync(call.Function, call.Args);
    }

    private void AfterRender(string function, params object?[] args)
    {
        _afterRender.Enqueue((function, args));
        StateHasChanged();
    }

    // ---- Loading and checking

    private async Task CheckAsync()
    {
        if (_isRefreshing) return;
        if (await RefreshAsync() != RefreshResult.Fresh) return;
        if (_outcomes.Values.Any(outcome => outcome.Status == AlertTriggerStatus.Error))
            _checkProblem = Messages.ShowError("Some alerts could not be checked.", CheckAsync);
        else Messages.Show("Alerts checked.");
    }

    // The pressed button is gone, so the keyboard goes on at the one that took its place.
    private async Task LoadAgainAsync()
    {
        await RefreshAsync();
        if (_openKey is null) AfterRender("focusIfKeyboard", _newSpot);
    }

    private async Task<RefreshResult> RefreshAsync()
    {
        var version = _refreshGate.Claim();
        _isRefreshing = true;
        _hasLoadError = false;
        StateHasChanged();
        var isFresh = false;
        try
        {
            var user = await LoginService.GetLoggedUser();
            if (!_refreshGate.IsCurrent(version)) return RefreshResult.Replaced;
            if (_userId is int previousUserId && previousUserId != user?.UserId)
            {
                _alerts = null;
                _outcomes.Clear();
            }
            _userId = user?.UserId;

            if (user is not null)
            {
                var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<AlertsPageSnapshot, AlertsPageModel>
                {
                    Key = SnapshotKey(user.UserId),
                    Gate = _refreshGate,
                    ClaimedVersion = version,
                    ToModel = snapshot => snapshot.UserId == user.UserId
                        && snapshot.Alerts is not null
                        && snapshot.Outcomes is not null
                        ? new AlertsPageModel(snapshot.Alerts, snapshot.Outcomes)
                        : null,
                    FetchAsync = FetchAlertsAsync,
                    ContentComparer = AlertsPageContentComparer.Instance,
                    ToSnapshot = model => new AlertsPageSnapshot
                    {
                        UserId = user.UserId,
                        Alerts = model.Alerts,
                        Outcomes = model.Outcomes,
                    },
                    OnSnapshotPainted = ShowAlertsAsync,
                    OnRefreshed = ShowAlertsAsync,
                });
                isFresh = result.Outcome is SnapshotRefreshOutcome.Refreshed or SnapshotRefreshOutcome.Unchanged;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to load financial alerts");
        }

        if (!_refreshGate.IsCurrent(version) || _isDisposed) return RefreshResult.Replaced;
        _isRefreshing = false;
        if (isFresh && _checkProblem is not null) Messages.Close(_checkProblem);
        if (!isFresh && _alerts is null) _hasLoadError = true;
        else if (!isFresh) _checkProblem = Messages.ShowError("Couldn’t check the alerts. These are the last values.", CheckAsync);
        // An address that leads to no alert is only known as such now.
        ShowOpenAlert();
        StateHasChanged();
        return isFresh ? RefreshResult.Fresh : RefreshResult.Failed;
    }

    private Task ShowAlertsAsync(AlertsPageModel model)
    {
        _alerts = [.. model.Alerts];
        _outcomes.Clear();
        foreach (var outcome in model.Outcomes)
            _outcomes[outcome.AlertId] = outcome;
        _allMatches = null;
        ShowOpenAlert();
        return InvokeAsync(StateHasChanged);
    }

    private static string SnapshotKey(int userId) => $"alerts-page:v2:{userId}";

    private async Task<AlertsPageModel?> FetchAlertsAsync()
    {
        var alerts = await HttpClient.GetAsync();
        var outcomes = await HttpClient.EvaluateAsync();
        if (alerts.Any(alert => outcomes.All(outcome => outcome.AlertId != alert.Id)))
            throw new InvalidOperationException("Alert evaluation returned incomplete results.");

        return new AlertsPageModel(alerts, outcomes);
    }

    private async Task<RefreshResult> RefreshAfterChangeAsync()
    {
        _refreshGate.Claim();
        await ForgetSnapshotAsync();
        return _isDisposed ? RefreshResult.Replaced : await RefreshAsync();
    }

    // The saved copy is from before the change, so it must not be shown again.
    private async Task ForgetSnapshotAsync()
    {
        if (_userId is not int userId) return;
        try
        {
            await SnapshotService.RemoveAsync(SnapshotKey(userId));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not remove the saved copy of the alerts");
        }
    }

    // Shows a confirmed change at once. The old value was for the alert as it was before, so it goes.
    private void Replace(FinancialAlertDto alert)
    {
        var place = _alerts?.FindIndex(existing => existing.Id == alert.Id) ?? -1;
        if (place < 0) _alerts = [.. _alerts ?? [], alert];
        else _alerts![place] = alert;
        _outcomes.Remove(alert.Id);
        if (_shown?.Id == alert.Id) _shown = alert;
        _allMatches = null;
    }

    // ---- Opening and closing

    private FinancialAlertDto? Find(string? key) => Guid.TryParse(key, out var id) ? Listed?.Find(alert => alert.Id == id) : null;

    // Follows the address, and the list when it changes.
    private void ShowOpenAlert()
    {
        if (_alerts is null || _isClosing || _isDisposed) return;

        var alert = Find(Alert);
        var key = Alert == _newAlert ? _newAlert : alert?.Id.ToString();
        if (key is null && Alert is not null)
        {
            // The first values may be old ones that do not have this alert yet.
            if (_isRefreshing && _openKey is null) return;
            // An alert that was deleted elsewhere, or no alert at all, leads to the list. A form that is being filled in stays.
            if (_openKey == Alert && _isEditing) return;
            Navigation.NavigateTo(_route, replace: true);
        }

        if (key == _openKey)
        {
            _shown = alert ?? _shown;
            return;
        }

        var previous = _openKey;
        _openKey = key;
        if (key is null)
        {
            AfterRender("placed", false, true, null, _focusAfterClosing ?? (Find(previous!) is null ? _newSpot : SpotOf(previous!)));
            _focusAfterClosing = null;
            return;
        }

        _shownKey = key;
        _shown = alert;
        _allMatches = null;
        _hasMatchesError = false;
        _isEditing = false;
        if (alert is null || IsWaitingForCurrency(alert)) StartForm(alert);
        AfterRender("placed", true, previous is not null, alert is null ? AlertFormModel.TitleField : _isEditing ? AlertFormModel.CurrencyField : _headingSpot, null);
    }

    private static string SpotOf(string key) => $"alert-{key}";

    private void Pick(FinancialAlertDto alert)
    {
        if (_openKey != alert.Id.ToString()) Open(alert.Id.ToString());
    }

    private void OpenNew()
    {
        if (_openKey != _newAlert) Open(_newAlert);
    }

    // One step in the history for the card, however many alerts are looked at.
    private void Open(string key) => Navigation.NavigateTo($"{_route}?alert={key}", new NavigationOptions
    {
        ReplaceHistoryEntry = _openKey is not null,
        HistoryEntryState = _openKey is null ? _openedFromList : Navigation.HistoryEntryState,
    });

    private async Task CloseAsync()
    {
        // Going back takes a moment, and a second step back would leave the page.
        if (_openKey is null || _isClosing) return;
        _isClosing = true;
        if (Navigation.HistoryEntryState == _openedFromList) await JS.InvokeVoidAsync("history.back");
        else Navigation.NavigateTo(_route, replace: true);
    }

    /// <summary>Escape goes back one step: the form, the alert.</summary>
    [JSInvokable]
    public Task OnEscapeAsync() => _isEditing ? CancelAsync() : CloseAsync();

    // ---- The form

    private bool IsWaitingForCurrency(FinancialAlertDto alert) => !alert.IsEnabled && AlertPresentation.NeedsCurrency(alert, _knownCurrencyIds);

    private void StartForm(FinancialAlertDto? alert)
    {
        _isEditing = true;
        _formErrors = AlertFormErrors.None;
        _formProblem = null;
        _form = alert is null
            ? new AlertFormModel { CurrencyId = (_preferredCurrency ?? SettingsService.GetCurrency()).Id }
            : AlertFormModel.FromDto(alert);
        // A stored currency that does not exist is dropped, so the user has to pick a real one.
        if (alert is not null && IsWaitingForCurrency(alert)) _form.CurrencyId = null;
        RebuildCurrencyOptions();
    }

    private void Edit()
    {
        if (_shown is null || _busy.Contains(_shown.Id)) return;
        StartForm(_shown);
        AfterRender("swapped", AlertFormModel.TitleField);
    }

    private Task CancelAsync()
    {
        // Without an alert to go back to, or with one that opens as a form, the card closes.
        if (_shown is null || Find(_openKey) is null || IsWaitingForCurrency(_shown)) return CloseAsync();
        _isEditing = false;
        AfterRender("swapped", _editSpot);
        return Task.CompletedTask;
    }

    private async Task SaveAsync()
    {
        if (!_isEditing || _savingForm is not null || _shown is not null && _busy.Contains(_shown.Id)) return;

        var form = _form;
        var alert = _shown;
        _formProblem = null;
        _formErrors = form.Validate();
        if (form.RequiresCurrency && _currencies.Count == 0) _formErrors = _formErrors with { Currency = "Not loaded yet." };
        if (_formErrors.FirstField is string field)
        {
            AfterRender("focus", field);
            return;
        }

        var turnsOn = alert is not null && IsWaitingForCurrency(alert);
        // The switch in the list may have been used since the form was opened.
        form.IsEnabled = alert is null || alert.IsEnabled || turnsOn;
        AlertSaveResult result;
        _savingForm = form;
        if (alert is not null) _busy.Add(alert.Id);
        try
        {
            result = await SendAsync(() => alert is null
                ? HttpClient.CreateAsync(form.ToCreateCommand())
                : HttpClient.UpdateAsync(alert.Id, form.ToUpdateCommand()));
        }
        finally
        {
            _savingForm = null;
            if (alert is not null) _busy.Remove(alert.Id);
        }

        // The card may have been closed, or show something else by now.
        var isShown = !_isDisposed && _openKey is not null && _isEditing && ReferenceEquals(form, _form);
        if (result is { Status: AlertSaveStatus.Saved, Alert: FinancialAlertDto saved })
        {
            Replace(saved);
            Messages.Show(alert is null ? "Alert created." : turnsOn && saved.IsEnabled ? "Alert saved and turned on." : "Alert saved.");
            if (isShown && alert is null) Open(saved.Id.ToString());
            else if (isShown)
            {
                _isEditing = false;
                AfterRender("swapped", _editSpot);
            }
            await RefreshAfterChangeAsync();
            return;
        }

        var problem = result.Status switch
        {
            AlertSaveStatus.Gone => "This alert was deleted in the meantime, so it cannot be saved.",
            AlertSaveStatus.Refused => "Not saved. Nothing has changed. Try again.",
            _ when alert is null => "The server did not confirm this, so the alert may exist already. Check the list before you try again.",
            _ => "The server did not confirm this, so the alert may or may not be saved. You can safely save it again."
        };
        if (isShown) _formProblem = problem;
        else Messages.ShowError($"{form.Title.Trim()}: {problem}");
        StateHasChanged();
        if (result.Status == AlertSaveStatus.Refused) return;
        // The list shows what the server has now; the form stays as it is.
        if (result.Status == AlertSaveStatus.Gone) _alerts?.RemoveAll(existing => existing.Id == alert?.Id);
        await RefreshAfterChangeAsync();
    }

    // ---- What else can be done with an alert

    private async Task ToggleAsync(FinancialAlertDto alert)
    {
        if (!_busy.Add(alert.Id)) return;
        var isEnabled = !alert.IsEnabled;
        AlertSaveResult result;
        try
        {
            result = await SendAsync(() => HttpClient.SetEnabledAsync(alert.Id, isEnabled));
        }
        finally
        {
            _busy.Remove(alert.Id);
        }

        if (result.Status == AlertSaveStatus.Saved)
        {
            Replace((Find(alert.Id.ToString()) ?? alert) with { IsEnabled = isEnabled });
            await RefreshAfterChangeAsync();
        }
        else if (result.Status == AlertSaveStatus.Refused)
            Messages.ShowError($"Not saved. {alert.Title} is still {(alert.IsEnabled ? "on" : "off")}.");
        else if (result.Status == AlertSaveStatus.Gone)
        {
            Messages.ShowError($"{alert.Title} was deleted in the meantime.");
            _alerts?.RemoveAll(existing => existing.Id == alert.Id);
            await RefreshAfterChangeAsync();
        }
        else await TellUnconfirmedToggleAsync(alert, isEnabled);
    }

    // Not confirmed, so the server is asked how it is now.
    private async Task TellUnconfirmedToggleAsync(FinancialAlertDto alert, bool isEnabled)
    {
        var refresh = await RefreshAfterChangeAsync();
        if (refresh == RefreshResult.Fresh)
        {
            if (Find(alert.Id.ToString()) is FinancialAlertDto now && now.IsEnabled != isEnabled)
                Messages.ShowError($"{alert.Title} is still {(now.IsEnabled ? "on" : "off")}.");
        }
        else
        {
            var problem = $"The server did not confirm this, so {alert.Title} may be on or off.";
            // On another page nobody can check the alerts.
            if (_isDisposed) Messages.ShowError(problem);
            else _checkProblem = Messages.ShowError(problem, CheckAsync);
        }
    }

    private async Task DeleteAsync()
    {
        if (_shown is not FinancialAlertDto alert || _isClosing || _busy.Contains(alert.Id)) return;

        var place = Listed?.FindIndex(existing => existing.Id == alert.Id) ?? 0;
        Messages.Delete(AlertPresentation.KeyOf(alert.Id), alert.Title, () => SendDeleteAsync(alert.Id), () => InvokeAsync(RefreshAfterChangeAsync));
        _focusAfterClosing = Listed is { Count: > 0 } left ? SpotOf(left[Math.Clamp(place, 0, left.Count - 1)].Id.ToString()) : _newSpot;
        await CloseAsync();
    }

    // The page may be gone by now. Returns why the alert is still there, or null when it is not.
    private async Task<string?> SendDeleteAsync(Guid id)
    {
        AlertSaveResult result;
        try
        {
            result = await HttpClient.DeleteAsync(id);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to delete a financial alert");
            result = new(AlertSaveStatus.Unknown);
        }

        if (result.Status is AlertSaveStatus.Saved or AlertSaveStatus.Gone) return null;
        if (result.Status == AlertSaveStatus.Refused) return "The server refused it.";
        // Not confirmed, so the server is asked whether the alert is still there. When that fails too, the message says so.
        return (await HttpClient.GetAsync()).Exists(alert => alert.Id == id) ? "It is still there." : null;
    }

    private async Task ShowAllMatchesAsync()
    {
        if (_shown is not FinancialAlertDto alert || _loadingMatchesOf == alert.Id) return;
        _loadingMatchesOf = alert.Id;
        _hasMatchesError = false;
        AlertEvaluationOutcome? outcome = null;
        try
        {
            outcome = await HttpClient.EvaluateAsync(alert.Id, includeAllMatchingTransactions: true);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to load all matching transactions of alert {AlertId}", alert.Id);
        }
        if (_loadingMatchesOf == alert.Id) _loadingMatchesOf = null;

        if (_openKey != alert.Id.ToString() || !ReferenceEquals(alert, _shown)) return;
        if (outcome?.MatchingTransactions is not { Count: > 0 } matches)
        {
            _hasMatchesError = true;
            return;
        }

        var firstNew = _outcomes.GetValueOrDefault(alert.Id)?.MatchingTransactions?.Count ?? 0;
        _outcomes[alert.Id] = outcome;
        _allMatches = matches;
        AfterRender("focusIfKeyboard", $"match-{firstNew}");
    }

    private async Task<AlertSaveResult> SendAsync(Func<Task<AlertSaveResult>> send)
    {
        try
        {
            StateHasChanged();
            return await send();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to change a financial alert");
            return new(AlertSaveStatus.Unknown);
        }
    }

    // ---- Currencies

    private async Task LoadFormOptionsAsync()
    {
        if (_isLoadingCurrencies) return;
        _isLoadingCurrencies = true;
        _hasCurrencyError = false;
        try
        {
            _currencies = [.. (await CurrencyHttpClient.GetAll()).OrderBy(currency => currency.ShortName)];
            _knownCurrencyIds = _currencies.Select(currency => currency.Id).ToHashSet();
            _preferredCurrency = await SettingsService.GetCurrencyAsync();
            _ownedCurrencyCodes = await LoadOwnedCurrencyCodesAsync();
            RebuildCurrencyOptions();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to load currency options for the alert form");
            _hasCurrencyError = true;
        }
        finally
        {
            _isLoadingCurrencies = false;
        }

        await InvokeAsync(StateHasChanged);
    }

    // The currencies the user has transactions in; when that is unknown or empty the form falls back to the whole catalog.
    private async Task<IReadOnlyList<string>> LoadOwnedCurrencyCodesAsync()
    {
        try
        {
            var user = await LoginService.GetLoggedUser();
            return user is null ? [] : await TransactionLogHttpClient.GetCurrencies(user.UserId);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Unable to load the currencies of the user's transactions; offering every currency");
            return [];
        }
    }

    /// <summary>
    /// Offers the currencies the user's transactions are in, plus the preferred one and the one the form currently holds,
    /// so an alert on a currency without transactions yet can still be edited. Falls back to the catalog when none are known.
    /// </summary>
    private void RebuildCurrencyOptions()
    {
        if (_ownedCurrencyCodes.Count == 0)
        {
            _currencyOptions = _currencies;
            return;
        }

        var owned = _ownedCurrencyCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _currencyOptions =
        [
            .. _currencies.Where(currency => owned.Contains(currency.ShortName)
                || currency.Id == _preferredCurrency?.Id
                || currency.Id == _form.CurrencyId)
        ];
    }

    private string? CurrencyCodeOf(FinancialAlertDto alert) =>
        alert.CurrencyId is int id ? _currencies.Find(currency => currency.Id == id)?.ShortName : null;

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        _refreshGate.Claim();
        Messages.Changed -= ShowListed;
        await DetachAsync();
        _self?.Dispose();
    }

    private async Task DetachAsync()
    {
        try
        {
            if (_script is not null)
            {
                await _script.InvokeVoidAsync("detach");
                await _script.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and its listeners with it.
        }
    }
}