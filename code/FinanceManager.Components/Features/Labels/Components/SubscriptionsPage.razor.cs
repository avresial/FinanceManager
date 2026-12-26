using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Features.Labels.HttpClients;
using FinanceManager.Components.Features.Labels.Models;
using FinanceManager.Components.Features.Labels.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Labels.Components;

/// <summary>
/// Coordinator for the Subscriptions page: resolves user and currency, runs the stale-while-revalidate
/// snapshot workflow for each of the page's two surfaces, and hands finished models to the views.
/// </summary>
/// <remarks>
/// The cost summary and the subscriptions are snapshotted separately — separate keys, separate content
/// equality — so a change that only moves the subscriptions (a renamed pattern, a new charge date) does not
/// repaint or rewrite the summary, and vice versa. The calendar and the payments list both draw from the
/// subscriptions; changing month never asks the server. Both are fed from the single subscriptions request
/// the page already made, so splitting the snapshots costs no extra HTTP call. See
/// docs/architecture/concepts/ui-snapshots.md.
/// </remarks>
public partial class SubscriptionsPage : ComponentBase, IDisposable
{
    /// <summary>How far the calendar goes forward: far enough to reach every yearly payment once.</summary>
    private const int _monthsAhead = 12;

    private bool _isSummaryLoading = true;
    private bool _isListLoading = true;
    private bool _hasFailed;
    private bool _showInactive;
    private RecurringCadence? _cadence;
    private CalendarMonth _month;
    private DateOnly? _selectedDay;
    private int? _userId;
    private Currency _currency = DefaultCurrency.PLN;
    private SubscriptionsSummaryModel _summary = SubscriptionsSummaryModel.Empty;
    private List<RecurringTransactionResult> _subscriptions = [];
    private readonly HashSet<Guid> _updating = [];

    // Shared by both surfaces so one reload claims a single version for the pair; a newer reload
    // then supersedes both together rather than leaving the summary and the list from different runs.
    private readonly RefreshVersionGate _refreshGate = new();
    private readonly CancellationTokenSource _disposed = new();

    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required RecurringTransactionDetectorHttpClient HttpClient { get; set; }
    [Inject] public required SubscriptionsSnapshotStore SnapshotStore { get; set; }
    [Inject] public required IDateTimeProvider DateTimeProvider { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required ILogger<SubscriptionsPage> Logger { get; set; }

    // Read on every render, so a page left open past midnight moves on to the new day.
    private DateOnly Today => DateOnly.FromDateTime(DateTimeProvider.UtcNow.ToLocalTime());

    protected override Task OnInitializedAsync()
    {
        _month = CalendarMonth.Of(Today);
        return LoadData();
    }

    private void ShowMonth(CalendarMonth month)
    {
        _month = month;
        _selectedDay = null;
    }

    private void SelectDay(DateOnly? day) => _selectedDay = day;

    private void OnCadenceChanged(RecurringCadence? cadence)
    {
        _cadence = cadence;
        _selectedDay = null;
    }

    private void OnShowInactiveChanged(bool showInactive)
    {
        _showInactive = showInactive;
        _selectedDay = null;
    }

    private async Task LoadData()
    {
        // Claimed here rather than inside the coordinator so the same version guards the logged-out
        // branch below and is shared by both surfaces.
        var version = _refreshGate.Claim();
        var cancellationToken = _disposed.Token;

        var user = await LoginService.GetLoggedUser();
        if (!_refreshGate.IsCurrent(version)) return;
        if (user is null)
        {
            _isSummaryLoading = false;
            _isListLoading = false;
            StateHasChanged();
            return;
        }

        _userId = user.UserId;
        _currency = await SettingsService.GetCurrencyAsync();
        if (!_refreshGate.IsCurrent(version)) return;

        var currency = _currency.ShortName;
        var currencyId = _currency.Id;

        // One request feeds both surfaces: the first surface to reach its fetch starts it, the other
        // awaits the same task. Lazy is thread-safe by default, so neither ordering issues a second call.
        var subscriptions = new Lazy<Task<List<RecurringTransactionResult>>>(
            async () => (await HttpClient.GetRecurringTransactions(user.UserId, currencyId, cancellationToken))
                .Where(x => !x.IsIncome)
                .ToList());

        // Run both surfaces concurrently so each paints its own snapshot as soon as it is read,
        // instead of the list waiting for the summary to finish reconciling.
        var summaryRun = SnapshotStore.RefreshSummaryAsync(
            user.UserId,
            currency,
            _refreshGate,
            version,
            async () => SubscriptionsSummaryModel.FromSubscriptions(await subscriptions.Value, currency),
            onSnapshotPainted: ShowSummary,
            onSnapshotMissing: () => ShowLoading(summary: true),
            onRefreshed: ShowSummary);

        var listRun = SnapshotStore.RefreshListAsync(
            user.UserId,
            currency,
            _refreshGate,
            version,
            async () => await subscriptions.Value,
            onSnapshotPainted: ShowSubscriptions,
            onSnapshotMissing: () => ShowLoading(summary: false),
            onRefreshed: ShowSubscriptions);

        await Task.WhenAll(summaryRun, listRun);
        if (!_refreshGate.IsCurrent(version)) return;

        var summaryResult = await summaryRun;
        var listResult = await listRun;

        _isSummaryLoading = false;
        _isListLoading = false;
        _hasFailed = listResult.IsBlockingFailure;

        // A failed request behind a painted snapshot keeps that snapshot on screen; only a surface
        // with nothing to show reports the failure. Both surfaces share the one request, so a single
        // message covers them.
        if (summaryResult.IsBlockingFailure || listResult.IsBlockingFailure)
        {
            Logger.LogError(summaryResult.Error ?? listResult.Error, "Unable to load subscriptions");
            Messages.ShowError("Unable to load subscriptions.");
        }

        StateHasChanged();
    }

    // The server stops working on a list nobody waits for.
    public void Dispose()
    {
        _refreshGate.Claim();
        _disposed.Cancel();
        _disposed.Dispose();
    }

    private Task ShowSummary(SubscriptionsSummaryModel model)
    {
        _summary = model;
        _isSummaryLoading = false;
        return InvokeAsync(StateHasChanged);
    }

    private Task ShowSubscriptions(List<RecurringTransactionResult> subscriptions)
    {
        _subscriptions = subscriptions;
        _isListLoading = false;
        return InvokeAsync(StateHasChanged);
    }

    private Task ShowLoading(bool summary)
    {
        if (summary)
            _isSummaryLoading = true;
        else
            _isListLoading = true;

        return InvokeAsync(StateHasChanged);
    }

    private Task ToggleMuted(RecurringTransactionResult item) =>
        Update(item, !item.IsMuted, item.IsCancelled, item.IsFlaggedForReview);

    private Task ToggleCancelled(RecurringTransactionResult item) =>
        Update(item, item.IsMuted, !item.IsCancelled, item.IsFlaggedForReview);

    private Task ToggleFlag(RecurringTransactionResult item) =>
        Update(item, item.IsMuted, item.IsCancelled, !item.IsFlaggedForReview);

    private async Task Update(
        RecurringTransactionResult item,
        bool isMuted,
        bool isCancelled,
        bool isFlaggedForReview)
    {
        if (_userId is null || !_updating.Add(item.PatternId)) return;

        try
        {
            var saved = await HttpClient.Update(
                _userId.Value,
                item.PatternId,
                new UpdateRecurringSubscription(isMuted, isCancelled, isFlaggedForReview));
            if (!saved)
            {
                Messages.ShowError("Unable to update this subscription.");
                return;
            }

            item.IsMuted = isMuted;
            item.IsCancelled = isCancelled;
            item.IsFlaggedForReview = isFlaggedForReview;
            _summary = SubscriptionsSummaryModel.FromSubscriptions(_subscriptions, _currency.ShortName);

            await PersistSnapshots();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Unable to update subscription {PatternId}", item.PatternId);
            Messages.ShowError("Unable to update this subscription.");
        }
        finally
        {
            _updating.Remove(item.PatternId);
        }
    }

    /// <summary>
    /// Re-persists both surfaces after a toggle so the next visit paints the state the user just
    /// produced instead of the pre-toggle one. Runs through the coordinator with the current models
    /// as the "fresh" data and no paint callbacks: it reconciles storage only, without re-requesting
    /// and without repainting what is already on screen.
    /// </summary>
    private Task PersistSnapshots()
    {
        if (_userId is null) return Task.CompletedTask;

        var version = _refreshGate.Claim();
        var currency = _currency.ShortName;
        var summary = _summary;
        var subscriptions = _subscriptions;

        return Task.WhenAll(
            SnapshotStore.RefreshSummaryAsync(_userId.Value, currency, _refreshGate, version,
                () => Task.FromResult<SubscriptionsSummaryModel?>(summary)),
            SnapshotStore.RefreshListAsync(_userId.Value, currency, _refreshGate, version,
                () => Task.FromResult<List<RecurringTransactionResult>?>(subscriptions)));
    }
}