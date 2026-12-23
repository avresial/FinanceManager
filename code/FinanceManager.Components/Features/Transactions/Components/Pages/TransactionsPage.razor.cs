using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.HttpClients;
using FinanceManager.Components.Features.Transactions.Bonds.Services;
using FinanceManager.Components.Features.Transactions.Components;
using FinanceManager.Components.Features.Transactions.Investments.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Components.Dialogs;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Contracts.Portfolio;
using FinanceManager.Contracts.Transactions.Bonds;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Components.Pages;

/// <summary>
/// Every cash, bond, investment and dividend transaction of the user in one newest-first list, grouped by day. The list is read
/// page by page through the transaction log cursor. Changing the date range or the kind, currency, direction or label filters starts
/// again from the newest entry of the new selection. Each entry renders with the account pages' own row
/// (details, labels, valuation, edit and delete); a successful edit or delete reloads from the first page.
/// A repeat visit paints the last first page of the same filters from a UI snapshot while the fresh one loads.
/// </summary>
public partial class TransactionsPage : ComponentBase, IAsyncDisposable
{
    public const int PageSize = 25;
    /// <summary>Skeleton rows below the list while the next page loads.</summary>
    public const int NextRowCount = 5;
    private const string _defaultRange = "3M";
    // With nothing painted, the list stays blank this long before the skeleton shows, so a fast load does not flash it.
    private static readonly TimeSpan _skeletonDelay = TimeSpan.FromSeconds(1);

    private readonly RefreshVersionGate _loadGate = new();
    private CancellationTokenSource? _loadCts;
    private int? _userId;
    private bool _disposed;

    private string? _search;
    private string _selectedRange = _defaultRange;
    private DateRange? _customRange;
    private DateTime _rangeStart;
    private DateTime _rangeEnd;
    private bool _rangeWasSelected;

    private IReadOnlyList<string> _currencies = [];
    private IReadOnlyList<string> _labels = [];
    // Reloads overlap (each save starts one), so only the newest label list is shown.
    private int _labelsGeneration;
    private TransactionLogFilter _filter = TransactionLogFilter.None;
    // The days marked in the custom range picker and the filters they were loaded for.
    private IReadOnlySet<DateOnly> _transactionDays = new HashSet<DateOnly>();
    private (TransactionLogFilter Filter, string? Search) _transactionDaysScope = (TransactionLogFilter.None, null);
    private int _transactionDaysGeneration;

    private List<TransactionHistoryItem> _entries = [];
    private List<DayGroup> _dayGroups = [];
    private TransactionLogCursor? _nextCursor;
    private bool _isLoading = true;
    // The rows on screen belong to the previous selection; they stay, dimmed and inert, until the new page arrives.
    private bool _isStale;
    // The kinds filter the rows (or empty state) on screen were loaded with; null until the first page has landed.
    private IReadOnlyList<TransactionKind>? _listedKinds;
    private TransactionKind _holdingsKind = TransactionKind.Bond;
    private bool _showSkeleton;
    // The first page's fresh request is still running; until it lands the cursor may be a painted snapshot's.
    private bool _isRefreshing;
    // The refresh behind a painted page failed: the painted rows stay with a notice, and Load more stays off until a
    // refresh succeeds, since the painted cursor may no longer match the data.
    private bool _refreshFailed;
    private bool _isLoadingMore;
    private bool _hasError;
    private bool _loadMoreFailed;
    // How many rows the last page fell short of the skeletons it replaced.
    private int _missingRowCount;
    // True only for an owner who has recorded nothing at all, so the empty list is a first-run prompt instead of "pick a longer date range".
    private bool _ownerHasNoTransactions;
    private DateTime? _latestOlderEntryDate;

    private bool HasActiveFilters => _filter.IsActive || !string.IsNullOrWhiteSpace(_search);
    private int? _matchCount;

    private string? MatchStatus => _matchCount is int count
        ? $"{count:N0} {(HasActiveFilters ? "matching " : "")}{(count == 1 ? "entry" : "entries")}"
        : null;

    private bool ShowsCashBalance => _filter.Kinds.Count == 0 || _filter.Kinds.Contains(TransactionKind.Cash);

    // Without cash the section shows the value of what is filtered to. Dividends come from investments, so they show those.
    private IReadOnlyList<TransactionKind> HoldingsKinds =>
    [
        .. _filter.Kinds.Select(kind => kind == TransactionKind.Bond ? TransactionKind.Bond : TransactionKind.Investment).Distinct().Order()
    ];

    private TransactionKind HoldingsKind => HoldingsKinds.Contains(_holdingsKind) ? _holdingsKind : HoldingsKinds[0];

    private string BalanceCaption => ShowsCashBalance ? "Cash balance"
        : HoldingsKind == TransactionKind.Bond ? "Bonds value" : "Investments value";

    // The chart follows the kinds and currencies only: a balance of some of the transactions would not be a balance.
    private bool ChartIgnoresFilters =>
        _filter.Direction is not null || _filter.Labels.Count != 0 || !string.IsNullOrWhiteSpace(_search);

    // An unknown ?range= or malformed ?from= falls back to the default window, so it counts as default too.
    private bool UsesDefaultRange => !_rangeWasSelected;

    private readonly Guid _viewportSubscriptionId = Guid.NewGuid();
    private bool _isMobile;
    // Phone widths only: the rows switch to their mobile layout from Md down, but the day net is cut short only on Xs/Sm.
    private bool _isCompact;

    // Row enrichment loaded after a page paints: bond definitions (shared across pages) and investment
    // valuations. A reset bumps the generation so replies for the previous selection are dropped.
    private BondDetailsRequestLoader? _bondDetailsLoader;
    private readonly Dictionary<int, BondDetails> _bondDetails = [];
    private readonly Dictionary<long, InvestmentTransactionValuationDto> _valuations = [];
    private CancellationTokenSource _enrichmentCts = new();
    private int _enrichmentGeneration;

    private InvestmentTransactionDto? _editingInvestment;
    private bool _investmentFormVisible;
    private DividendPaymentDto? _editingDividend;

    private bool _insightsOpen;

    private bool _addVisible;
    private int _holdingsVersion;
    private MaturedBondHoldingDto? _redemption;
    private AddTransactionKind _addKind = AddTransactionKind.Cash;

    /// <summary><c>?search=</c> pre-fills the text search, so a filtered view can be linked to directly.</summary>
    [SupplyParameterFromQuery(Name = "search")] public string? Search { get; set; }

    /// <summary><c>?dialog=add-entry</c> opens the add dialog once on arrival; <c>?kind=</c> (cash, bond, investment or dividend) only picks the kind it opens on and is not a filter.</summary>
    [SupplyParameterFromQuery(Name = "dialog")] public string? Dialog { get; set; }

    [SupplyParameterFromQuery(Name = "kind")] public string? Kind { get; set; }

    /// <summary><c>?currency=EUR</c> opens the list filtered to the cash transactions in that currency, the way distribution rows link to them.</summary>
    [SupplyParameterFromQuery(Name = "currency")] public string? Currency { get; set; }

    /// <summary><c>?direction=in</c> or <c>out</c> opens the list on one direction; anything else lists both.</summary>
    [SupplyParameterFromQuery(Name = "direction")] public string? Direction { get; set; }

    /// <summary><c>?label=Groceries</c> (repeatable) opens the list filtered to the entries carrying any of those labels.</summary>
    [SupplyParameterFromQuery(Name = "label")] public string[]? Label { get; set; }

    /// <summary><c>?range=</c> picks one of the toolbar's preset ranges (e.g. 1M, YTD); anything else keeps the default.</summary>
    [SupplyParameterFromQuery(Name = "range")] public string? Range { get; set; }

    /// <summary><c>?from=yyyy-MM-dd</c> opens a custom range from that day to today, for links to transactions older than every preset; a valid <c>from</c> wins over <c>range</c>.</summary>
    [SupplyParameterFromQuery(Name = "from")] public string? From { get; set; }

    [Inject] public required ILogger<TransactionsPage> Logger { get; set; }
    [Inject] public required TransactionLogHttpClient TransactionLogHttpClient { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required TransactionDataSynchronizationService TransactionDataSynchronizationService { get; set; }
    [Inject] public required TransactionsSnapshotStore SnapshotStore { get; set; }
    [Inject] public required BondDetailsHttpClient BondDetailsHttpClient { get; set; }
    [Inject] public required InvestmentValuationHttpClient InvestmentValuationHttpClient { get; set; }
    [Inject] public required InvestmentTradesHttpClient InvestmentTradesHttpClient { get; set; }
    [Inject] public required DividendPaymentHttpClient DividendPaymentHttpClient { get; set; }
    [Inject] public required IDialogService DialogService { get; set; }
    [Inject] public required ISettingsService SettingsService { get; set; }
    [Inject] public required ISnackbar Snackbar { get; set; }
    [Inject] public required NavigationManager Navigation { get; set; }
    [Inject] public required IBrowserViewportService BrowserViewportService { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (!string.IsNullOrWhiteSpace(Search)) _search = Search.Trim();
        if (TransactionLogToolbar.Ranges.FirstOrDefault(range => range.Equals(Range, StringComparison.OrdinalIgnoreCase)) is string preset)
        {
            _rangeWasSelected = true;
            _selectedRange = preset;
        }
        if (DateTime.TryParseExact(From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from))
        {
            _rangeWasSelected = true;
            _selectedRange = DateRangeHelper.CustomRangeKey;
            _customRange = new DateRange(from, DateTime.UtcNow.Date);
        }
        if (!string.IsNullOrWhiteSpace(Currency))
            _filter = new TransactionLogFilter([TransactionKind.Cash], [Currency.Trim().ToUpperInvariant()]);
        _filter = _filter with
        {
            Direction = Direction?.Trim().ToLowerInvariant() switch { "in" => TransactionFlow.In, "out" => TransactionFlow.Out, _ => null }
        };
        if (Label is { Length: > 0 })
            _filter = _filter with
            {
                // Capped like the menu, so a long link still loads instead of failing the endpoint's limit.
                Labels = [.. Label.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(TransactionLogQuery.MaxLabels)]
            };
        ApplyRange();
        if (string.Equals(Dialog, "add-entry", StringComparison.OrdinalIgnoreCase))
        {
            _addKind = Enum.TryParse<AddTransactionKind>(Kind, ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind : AddTransactionKind.Cash;
            _addVisible = true;
        }
        // Rows publish this after a successful cash or bond edit/delete; the list then starts over so moved
        // or removed entries show up. Cancelled edits do not publish.
        TransactionDataSynchronizationService.TransactionsChanged += OnTransactionsChanged;
        var user = await LoginService.GetLoggedUser();
        if (_disposed) return;

        _userId = user?.UserId;
        // The currency and label lists only feed the filter options, so they must not delay (or fail) the first page.
        var currenciesTask = LoadCurrenciesAsync(user?.UserId);
        var labelsTask = LoadLabelsAsync(user?.UserId);
        await LoadAsync(reset: true);
        await Task.WhenAll(currenciesTask, labelsTask);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        // Same breakpoint as the account pages, so the rows lay out as they do there.
        await BrowserViewportService.SubscribeAsync(_viewportSubscriptionId, async args =>
        {
            var isMobile = args.Breakpoint is Breakpoint.Xs or Breakpoint.Sm or Breakpoint.Md;
            var isCompact = args.Breakpoint is Breakpoint.Xs or Breakpoint.Sm;
            if (isMobile == _isMobile && isCompact == _isCompact) return;
            _isMobile = isMobile;
            _isCompact = isCompact;
            await InvokeAsync(StateHasChanged);
        }, fireImmediately: true);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        TransactionDataSynchronizationService.TransactionsChanged -= OnTransactionsChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _enrichmentCts.Cancel();
        _enrichmentCts.Dispose();
        try
        {
            await BrowserViewportService.UnsubscribeAsync(_viewportSubscriptionId);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to unsubscribe from BrowserViewportService");
        }
    }

    private void OnTransactionsChanged() => _ = InvokeAsync(ReloadAsync);

    // A save or delete can add the first or remove the last transaction of a currency or label, so the filter options reload with the list.
    private Task ReloadAsync()
    {
        if (_disposed) return Task.CompletedTask;
        // A saved entry may have changed the outstanding units. Discard any old redemption shortcuts immediately.
        _holdingsVersion++;
        StateHasChanged();
        return Task.WhenAll(LoadAsync(reset: true), LoadCurrenciesAsync(_userId), LoadLabelsAsync(_userId));
    }

    private Task OnRangeChanged(string range)
    {
        _rangeWasSelected = true;
        _selectedRange = range;
        ApplyRange();
        return LoadSelectionAsync();
    }

    private Task OnCustomRangeChanged(DateRange? range)
    {
        // MudDateRangePicker echoes DateRangeChanged when its DateRange parameter is updated programmatically (e.g. ShowOlderEntries).
        if (_selectedRange == DateRangeHelper.CustomRangeKey && _customRange?.Start == range?.Start && _customRange?.End == range?.End)
            return Task.CompletedTask;
        _rangeWasSelected = true;
        _customRange = range;
        _selectedRange = DateRangeHelper.CustomRangeKey;
        ApplyRange();
        return LoadSelectionAsync();
    }

    private Task ShowOlderEntries() =>
        UsesDefaultRange && !HasActiveFilters && _latestOlderEntryDate is DateTime date
            ? OnCustomRangeChanged(new DateRange(date, DateTime.UtcNow.Date))
            : Task.CompletedTask;

    private Task OnFilterChanged(TransactionLogFilter filter)
    {
        _filter = filter;
        return LoadSelectionAsync();
    }

    private Task OnSearchChanged(string? search)
    {
        _search = search;
        return LoadSelectionAsync();
    }

    // The filter offers only the currencies the user's own transactions are in.
    private async Task LoadCurrenciesAsync(int? userId)
    {
        if (userId is not int id) return;
        try
        {
            var currencies = await TransactionLogHttpClient.GetCurrencies(id);
            if (_disposed) return;
            _currencies = currencies;
            StateHasChanged();
        }
        catch (Exception ex)
        {
            // Without the list the currency select stays hidden; the kind chips and the log itself still work.
            Logger.LogError(ex, "Failed to load the currencies for the transaction filters.");
        }
    }

    // The label filter offers only the labels on the user's own entries: the label catalog is shared by every user.
    private async Task LoadLabelsAsync(int? userId)
    {
        if (userId is not int id) return;
        var generation = ++_labelsGeneration;
        try
        {
            var labels = await TransactionLogHttpClient.GetLabelNames(id);
            if (_disposed || generation != _labelsGeneration) return;
            _labels = labels;
            StateHasChanged();
        }
        catch (Exception ex)
        {
            // Without the list the label filter stays hidden (unless the URL selected labels); the log itself still works.
            Logger.LogError(ex, "Failed to load the labels for the transaction filters.");
        }
    }

    // Marks the days the picker can lead to: every day up to now the current filters would list. Each opening reloads them, showing
    // the last ones of the same filters meanwhile.
    private async Task LoadTransactionDaysAsync()
    {
        if (_userId is not int userId) return;
        var generation = ++_transactionDaysGeneration;
        var scope = (_filter, _search);
        if (_transactionDaysScope != scope)
        {
            _transactionDaysScope = scope;
            _transactionDays = new HashSet<DateOnly>();
        }
        try
        {
            var query = BuildQuery() with { Start = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), End = DateTime.UtcNow };
            var days = await TransactionLogHttpClient.GetDays(userId, query);
            if (_disposed || generation != _transactionDaysGeneration) return;
            _transactionDays = days.ToHashSet();
        }
        catch (Exception ex)
        {
            // The picker still works without the marks.
            Logger.LogWarning(ex, "Failed to load the days with transactions for the date picker.");
        }
    }

    private void ApplyRange()
    {
        var now = DateTime.UtcNow;
        var (start, end) = DateRangeHelper.GetRange(
            _selectedRange, _customRange?.Start, _customRange?.End, now.AddMonths(-3), now.AddMonths(-3), now);

        // Whole days from the start day on, and explicitly UTC so the endpoint reads them the same way.
        start = DateTime.SpecifyKind(start.Date, DateTimeKind.Utc);
        end = DateTime.SpecifyKind(end, DateTimeKind.Utc);
        _rangeStart = start > end ? DateTime.SpecifyKind(end.Date, DateTimeKind.Utc) : start;
        _rangeEnd = end;
    }

    private TransactionLogQuery BuildQuery(TransactionLogCursor? cursor = null) =>
        new(_rangeStart, _rangeEnd, PageSize, cursor, _filter.Kinds, _filter.Currencies, _search, _filter.Direction, _filter.Labels);

    private Task Retry() => LoadAsync(reset: true);

    // Rows' worth of space below the list. A page that shrinks while the user is at its end pulls the rows above down, so the
    // space stays after a failed load, and after a last page shorter than the skeletons it replaced.
    private int FooterRowCount =>
        _nextCursor is null ? _missingRowCount
        : _refreshFailed || (_isRefreshing && !_isStale) ? 0
        : NextRowCount;

    private Task LoadMore() => LoadAsync(reset: false);

    // Another range, filter or search: the rows on screen are still true, just not the ones asked for, so they hold the page's
    // height until the new ones arrive. After the user's own change they may be wrong, so ReloadAsync does not keep them.
    private Task LoadSelectionAsync() => LoadFirstPageAsync(keepRows: true);

    private Task LoadAsync(bool reset) => reset ? LoadFirstPageAsync() : LoadNextPageAsync();

    // A newer load (a range change, a retry) supersedes whatever is in flight: its request is
    // cancelled and, should its response still arrive, the version gate keeps it from being shown.
    private (CancellationTokenSource Cts, int Version) BeginLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        return (cts, _loadGate.Claim());
    }

    // Stale-while-revalidate: paint the last first page of these filters at once, always re-fetch, and repaint only
    // when the page changed. See docs/architecture/concepts/ui-snapshots.md.
    private async Task LoadFirstPageAsync(bool keepRows = false)
    {
        // A save or delete can finish after the user left the page; there is nothing left to reload.
        if (_disposed) return;
        var (cts, version) = BeginLoad();

        CancelEnrichment();
        if (!keepRows) ClearRows();
        _isStale = _entries.Count > 0;
        _ownerHasNoTransactions = false;
        _latestOlderEntryDate = null;
        _isLoading = !_isStale;
        _showSkeleton = false;
        _isRefreshing = true;
        _refreshFailed = false;
        _isLoadingMore = false;
        _hasError = false;
        _loadMoreFailed = false;
        StateHasChanged();

        if (_userId is int userId)
        {
            var painted = false;
            // Kept off the snapshot: an older-entry hint only belongs to a fresh empty default-range response and would go stale in storage.
            DateTime? latestOlderEntryDate = null;
            var query = BuildQuery();
            var unfiltered = !HasActiveFilters;
            var usesDefaultRange = UsesDefaultRange;
            var result = await SnapshotStore.RefreshFirstPageAsync(
                userId,
                TransactionsSnapshotStore.BuildScope(_selectedRange, _customRange?.Start, _customRange?.End, _filter.Kinds, _filter.Currencies, _search, _filter.Direction, _filter.Labels),
                _loadGate,
                version,
                fetchAsync: async () =>
                {
                    var fetched = await FetchFirstPageAsync(userId, query, unfiltered, usesDefaultRange, showSkeletonWhenSlow: !painted && !_isStale, version, cts.Token);
                    if (fetched is null) return null;
                    latestOlderEntryDate = fetched.LatestOlderEntryDate;
                    return fetched.Model;
                },
                onSnapshotPainted: model =>
                {
                    painted = true;
                    ResetEnrichment();
                    return ShowFirstPage(model, latestOlderEntryDate: null);
                },
                onRefreshed: model =>
                {
                    // A changed page replaces the painted one, so the painted rows' enrichment still in flight must not
                    // land on top of the fresh rows' (the same purchase can be on both pages).
                    ResetEnrichment();
                    return ShowFirstPage(model, latestOlderEntryDate);
                });
            if (_disposed || !_loadGate.IsCurrent(version)) return;

            // An unchanged empty refresh skips onRefreshed, so apply the fresh older-entry hint without rewriting the snapshot.
            if (result.Outcome == SnapshotRefreshOutcome.Unchanged)
                _latestOlderEntryDate = latestOlderEntryDate;

            // A failed refresh behind a painted page keeps it on screen under a notice; only an empty screen turns into the error state.
            if (result.Outcome == SnapshotRefreshOutcome.Failed)
            {
                Logger.LogError(result.Error, "Failed to load the transactions page.");
                _hasError = result.IsBlockingFailure;
                _refreshFailed = !result.IsBlockingFailure;
            }
        }

        // Nothing replaced the previous selection's rows, so they must not pass for the new one's.
        if (_isStale) ClearRows();
        _listedKinds = _filter.Kinds;
        _isLoading = false;
        _showSkeleton = false;
        _isRefreshing = false;
        StateHasChanged();
    }

    private void ClearRows()
    {
        _valuations.Clear();
        _entries = [];
        _dayGroups = [];
        _nextCursor = null;
        _isStale = false;
    }

    // Returns null only for a load cancelled by a newer one, which the coordinator then treats as superseded.
    // An HttpClient timeout also surfaces as a cancellation but is a failure, so it propagates.
    private async Task<FreshFirstPage?> FetchFirstPageAsync(
        int userId, TransactionLogQuery query, bool unfiltered, bool usesDefaultRange, bool showSkeletonWhenSlow, int version, CancellationToken cancellationToken)
    {
        var load = LoadFirstPageModelAsync(userId, query, unfiltered, usesDefaultRange, cancellationToken);

        // With nothing painted the list is blank, so show the skeleton once the load looks slow.
        if (showSkeletonWhenSlow && await Task.WhenAny(load, Task.Delay(_skeletonDelay, cancellationToken)) != load
            && !_disposed && _loadGate.IsCurrent(version))
        {
            _showSkeleton = true;
            StateHasChanged();
        }

        try
        {
            return await load;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<FreshFirstPage> LoadFirstPageModelAsync(
        int userId, TransactionLogQuery query, bool unfiltered, bool usesDefaultRange, CancellationToken cancellationToken)
    {
        var page = await TransactionLogHttpClient.GetItemsPageDto(userId, query, cancellationToken);
        DateTime? latestOlderEntryDate = null;
        var ownerHasNoTransactions = false;
        if (page.Items.Count == 0 && unfiltered)
        {
            if (usesDefaultRange)
                latestOlderEntryDate = await FindLatestOlderEntryDateAsync(userId, query.Start, cancellationToken);

            ownerHasNoTransactions = latestOlderEntryDate is null && !await HasAnyTransactionsAsync(userId, cancellationToken);
        }
        return new FreshFirstPage(new TransactionsFirstPageModel(page, ownerHasNoTransactions), latestOlderEntryDate);
    }

    // Used for both the painted snapshot and a changed fresh page. Row enrichment starts from either; a refresh that
    // matches the painted page never gets here, so the enrichment of the painted rows stands.
    private Task ShowFirstPage(TransactionsFirstPageModel model, DateTime? latestOlderEntryDate)
    {
        if (_disposed) return Task.CompletedTask;

        var page = TransactionLogHttpClient.ToHistoryPage(model.Page);
        _entries = [.. page.Items];
        _nextCursor = page.NextCursor;
        _missingRowCount = 0;
        _dayGroups = BuildDayGroups(_entries, lastDayMayContinue: _nextCursor is not null);
        _ownerHasNoTransactions = model.OwnerHasNoTransactions;
        _latestOlderEntryDate = latestOlderEntryDate;
        _listedKinds = _filter.Kinds;
        _isStale = false;
        _isLoading = false;
        _showSkeleton = false;
        StateHasChanged();
        _ = EnrichAsync(page.Items);
        return Task.CompletedTask;
    }

    private async Task LoadNextPageAsync()
    {
        // Until a refresh lands, the cursor on screen may still be a painted snapshot's, so the next page waits for the fresh one.
        if (_disposed || _isLoadingMore || _isRefreshing || _refreshFailed || _nextCursor is not TransactionLogCursor cursor || _userId is not int userId) return;
        var (cts, version) = BeginLoad();

        _isLoadingMore = true;
        _loadMoreFailed = false;
        StateHasChanged();

        try
        {
            var page = await TransactionLogHttpClient.GetItemsPage(userId, BuildQuery(cursor), cts.Token);
            if (_disposed || !_loadGate.IsCurrent(version)) return;

            _entries = [.. _entries, .. page.Items];
            _nextCursor = page.NextCursor;
            _missingRowCount = Math.Max(0, NextRowCount - page.Items.Count);
            _dayGroups = BuildDayGroups(_entries, lastDayMayContinue: _nextCursor is not null);
            _ = EnrichAsync(page.Items);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Cancelled by a newer load (or disposal), which now owns the loading state.
            return;
        }
        catch (Exception ex)
        {
            if (_disposed || !_loadGate.IsCurrent(version)) return;

            // A failed later page keeps what is already shown and offers a retry below it.
            Logger.LogError(ex, "Failed to load more transactions.");
            _loadMoreFailed = true;
        }

        _isLoadingMore = false;
        StateHasChanged();
    }

    private async Task<DateTime?> FindLatestOlderEntryDateAsync(int userId, DateTime rangeStart, CancellationToken cancellationToken)
    {
        try
        {
            // The feed is newest first and its end is inclusive, so stop just before the current range.
            var query = new TransactionLogQuery(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), rangeStart.AddTicks(-1), PageSize: 1);
            var olderPage = await TransactionLogHttpClient.GetItemsPage(userId, query, cancellationToken);
            return olderPage.Items.FirstOrDefault()?.Date.Date;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "Failed to find the latest transaction before the selected range.");
            return null;
        }
    }

    // The date range may simply be empty, so an empty first page asks whether the owner has anything at all. A failed check assumes they do.
    private async Task<bool> HasAnyTransactionsAsync(int userId, CancellationToken cancellationToken)
    {
        try
        {
            return await TransactionLogHttpClient.HasAnyTransactions(userId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Failed to check whether the user has any transactions.");
            return true;
        }
    }

    // The feed is newest first, so only the oldest loaded day can continue on the next page; while a next cursor
    // exists that day is marked partial and its header net reads as a running sum, not the day's total.
    internal static List<DayGroup> BuildDayGroups(IEnumerable<TransactionHistoryItem> entries, bool lastDayMayContinue)
    {
        List<DayGroup> groups =
        [
            .. entries.GroupBy(entry => entry.Date.Date).Select(day => new DayGroup(day.Key, [.. day], IsPartial: false))
        ];
        if (lastDayMayContinue && groups.Count > 0)
            groups[^1] = groups[^1] with { IsPartial = true };
        return groups;
    }

    private void ResetEnrichment()
    {
        CancelEnrichment();
        _valuations.Clear();
    }

    // Stops loads still in flight but keeps what the rows on screen already show.
    private void CancelEnrichment()
    {
        _enrichmentGeneration++;
        _enrichmentCts.Cancel();
        _enrichmentCts.Dispose();
        _enrichmentCts = new CancellationTokenSource();
    }

    // Loads what the rows need beyond the feed, after the page has painted: bond definitions for the bond
    // valuation details and the valuations of the page's purchases (the only trades the
    // row values). Failures leave the rows on their fallbacks, exactly as on the account pages.
    private async Task EnrichAsync(IReadOnlyList<TransactionHistoryItem> items)
    {
        var generation = _enrichmentGeneration;
        var token = _enrichmentCts.Token;

        var bondDetailsIds = items.OfType<BondTransactionHistoryItem>().Select(item => item.Entry.BondDetailsId)
            .Distinct().Where(id => !_bondDetails.ContainsKey(id)).ToList();
        // Trades are valued as the owner's pooled holdings, so a purchase counts whether or not it is linked to an account.
        var buyIds = items.OfType<InvestmentTransactionHistoryItem>()
            .Where(item => item.Transaction.Type == InvestmentTransactionTypeDto.Buy)
            .Select(item => item.Transaction.Id)
            .ToList();
        if (bondDetailsIds.Count == 0 && buyIds.Count == 0) return;

        var bondTask = LoadBondDetailsAsync(bondDetailsIds);
        var valuationTask = LoadValuationsAsync(buyIds, token);
        await Task.WhenAll(bondTask, valuationTask);

        if (_disposed) return;
        foreach (var details in bondTask.Result)
            _bondDetails[details.Id] = details;
        if (generation == _enrichmentGeneration)
            foreach (var valuation in valuationTask.Result)
                _valuations[valuation.TransactionId] = valuation;
        StateHasChanged();
    }

    // Each definition loads on its own, so one failed lookup leaves the other bond rows' details intact.
    private async Task<List<BondDetails>> LoadBondDetailsAsync(IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0) return [];
        var loader = _bondDetailsLoader ??= new(id => BondDetailsHttpClient.GetById(id));
        var details = await Task.WhenAll(ids.Select(async id =>
        {
            try
            {
                return await loader.LoadAsync(id);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to load bond details {BondDetailsId} for the transactions page.", id);
                return null;
            }
        }));
        return [.. details.OfType<BondDetails>()];
    }

    private async Task<List<InvestmentTransactionValuationDto>> LoadValuationsAsync(
        IReadOnlyCollection<long> buyIds, CancellationToken cancellationToken)
    {
        if (buyIds.Count == 0) return [];
        try
        {
            var currency = await SettingsService.GetCurrencyAsync();
            return [.. await InvestmentValuationHttpClient.GetTransactionValuationsAsync(currency.Id, buyIds, cancellationToken)];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load transaction valuations for the transactions page.");
            return [];
        }
    }

    // Opens on the single kind the list is filtered to, else on cash.
    private void OpenAdd()
    {
        _redemption = null;
        _addKind = _filter.Kinds is [var only] ? ToAddKind(only) : AddTransactionKind.Cash;
        _addVisible = true;
    }

    private void OpenRedemption(MaturedBondHoldingDto holding)
    {
        _redemption = holding;
        _addKind = AddTransactionKind.Bond;
        _addVisible = true;
    }

    private static AddTransactionKind ToAddKind(TransactionKind kind) => kind switch
    {
        TransactionKind.Bond => AddTransactionKind.Bond,
        TransactionKind.Investment => AddTransactionKind.Investment,
        TransactionKind.Dividend => AddTransactionKind.Dividend,
        _ => AddTransactionKind.Cash
    };

    private void OnAddVisibleChanged(bool visible)
    {
        _addVisible = visible;
        if (!visible) _redemption = null;
        if (visible || (Dialog is null && Kind is null)) return;
        // ?dialog=add-entry&kind=… only opens the dialog on arrival; once it closes the link must not reopen it on reload or share.
        var cleaned = Navigation.GetUriWithQueryParameters(new Dictionary<string, object?> { ["dialog"] = null, ["kind"] = null });
        Navigation.NavigateTo(cleaned, new NavigationOptions { ReplaceHistoryEntry = true });
    }

    private void OpenInsights() => _insightsOpen = true;

    private Task ClearFilters()
    {
        _filter = TransactionLogFilter.None;
        _search = null;
        return LoadSelectionAsync();
    }

    // The export starts on what the list shows: its range, and the single cash or bond kind and currency filtered to.
    private async Task OpenExportAsync()
    {
        DialogParameters<TransactionsExportDialog> parameters = new()
        {
            { x => x.Kind, _filter.Kinds is [var only] ? only : TransactionKind.Cash },
            { x => x.CurrencyCode, _filter.Currencies is [var code] ? code : null },
            { x => x.RangeStart, _rangeStart },
            { x => x.RangeEnd, _rangeEnd },
        };
        await DialogService.ShowAsync<TransactionsExportDialog>("Export CSV", parameters, new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.Small, FullWidth = true });
    }

    private void ShowInvestmentEdit(InvestmentTransactionDto transaction)
    {
        _editingInvestment = transaction;
        _investmentFormVisible = true;
    }

    private Task OnInvestmentFormVisibleChanged(bool visible)
    {
        _investmentFormVisible = visible;
        if (!visible) _editingInvestment = null;
        return Task.CompletedTask;
    }

    // The first buy or dividend can reveal Assets in the menu, so a save is published like a cash or bond edit: the menu
    // and this page's own subscriber both reload from that one event, which keeps the list from reloading twice.
    private Task OnEntrySavedAsync() => TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();

    private Task OnInvestmentSavedAsync()
    {
        _investmentFormVisible = false;
        _editingInvestment = null;
        return TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
    }

    private async Task DeleteInvestmentAsync(InvestmentTransactionDto transaction)
    {
        try
        {
            await InvestmentTradesHttpClient.DeleteAsync(transaction.Id);
            Snackbar.Add("Transaction removed.", Severity.Success);
            await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to delete investment transaction {TransactionId}", transaction.Id);
            Snackbar.Add("Could not remove the transaction.", Severity.Error);
        }
    }

    private void ShowDividendEdit(DividendPaymentDto payment) => _editingDividend = payment;

    private void OnDividendFormVisibleChanged(bool visible)
    {
        if (!visible) _editingDividend = null;
    }

    private Task OnDividendSavedAsync()
    {
        _editingDividend = null;
        return TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
    }

    // Unlike a trade, a payout is removed only after a confirmation, as on the old dividend list.
    private async Task DeleteDividendAsync(DividendPaymentDto payment)
    {
        var date = DateFormatter.Format(payment.PaymentDate);
        var parameters = new DialogParameters<ConfirmDeleteDialog>
        {
            { x => x.Title, "Delete dividend" },
            { x => x.Message, $"Delete {payment.Ticker} dividend received on {date}?" }
        };
        var dialog = await DialogService.ShowAsync<ConfirmDeleteDialog>("Delete dividend", parameters);
        var result = await dialog.Result;
        if (_disposed || result is null || result.Canceled) return;
        try
        {
            await DividendPaymentHttpClient.DeleteAsync(payment.Id);
            Snackbar.Add("Dividend removed.", Severity.Success);
            await TransactionDataSynchronizationService.NotifyTransactionsChangedAsync();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to delete dividend payment {PaymentId}", payment.Id);
            Snackbar.Add("Could not remove the dividend.", Severity.Error);
        }
    }

    internal sealed record DayGroup(DateTime Day, IReadOnlyList<TransactionHistoryItem> Items, bool IsPartial);

    private sealed record FreshFirstPage(TransactionsFirstPageModel Model, DateTime? LatestOlderEntryDate);
}