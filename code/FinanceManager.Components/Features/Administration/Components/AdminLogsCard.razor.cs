using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Administration.Logging;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminLogsCard : ComponentBase, IAsyncDisposable
{
    private const int _maxProblems = 5;
    private const int _readLimit = 50;

    // Gate only orders REST reads against each other (initial load vs reconnect re-read) and dispose.
    // Live entries never claim it: entries are a set, so they are merged instead of superseding reads.
    private readonly RefreshVersionGate _gate = new();
    // Last list from a snapshot or a REST read (already merged with live entries); null until one exists.
    private List<AdminLogEntryView>? _baseline;
    // Top entries received from the hub since the card was created. Every REST result and snapshot paint
    // is merged with these, so a late read can never drop a newer live entry.
    private List<AdminLogEntryView> _live = [];
    private string? _loadError;
    private readonly object _liveUpdatesStatus = new();
    private List<Problem>? _problems;
    private ProblemKey? _selected;
    private List<Problem>? _inspectionRows;
    private Problem? SelectedProblem => _inspectionRows?.Find(problem => problem.Key == _selected);
    private ElementReference _listHeading;
    private ElementReference _detailsHeading;
    private readonly Dictionary<ProblemKey, ElementReference> _rows = [];
    private ElementReference? _nextFocus;
    private bool _focusDetails;
    private HubConnection? _hubConnection;
    private int? _userId;
    private bool _disposed;

    [Inject] public required AdminLogsHttpClient AdminLogsHttpClient { get; set; }
    [Inject] public required NavigationManager NavigationManager { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required ISnapshotRefreshCoordinator SnapshotRefreshCoordinator { get; set; }
    [Inject] public required ISnapshotService SnapshotService { get; set; }
    [Inject] public required ILogger<AdminLogsCard> Logger { get; set; }

    [Inject] public required StatusMessages Messages { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private static string LocalTimestamp(AdminLogEntryView entry) =>
        DateFormatter.FormatDateTime(entry.TimestampUtc.ToLocalTime());

    internal static string RowTimestamp(DateTime localTimestamp, DateTime today) =>
        localTimestamp.Date == today.Date
            ? localTimestamp.ToString("HH:mm", DateFormatter.Culture)
            : DateFormatter.FormatDayMonth(localTimestamp);

    private void Open(Problem problem, List<Problem> problems)
    {
        _selected = problem.Key;
        _inspectionRows = problems;
        _focusDetails = true;
    }

    private void Close()
    {
        _nextFocus = _selected is ProblemKey selected &&
                     _problems?.Exists(problem => problem.Key == selected) == true &&
                     _rows.TryGetValue(selected, out var row) ? row : _listHeading;
        _selected = null;
        _inspectionRows = null;
    }

    private void HandleKey(KeyboardEventArgs args)
    {
        if (args.Key == "Escape" && _selected is not null)
            Close();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var visible = _inspectionRows ?? _problems;
        foreach (var key in _rows.Keys.Where(key => visible?.Exists(problem => problem.Key == key) != true).ToArray())
            _rows.Remove(key);

        if (_nextFocus is ElementReference target)
        {
            _nextFocus = null;
            await target.FocusAsync(preventScroll: true);
        }
        else if (_focusDetails)
        {
            _focusDetails = false;
            await _detailsHeading.FocusAsync(preventScroll: true);
        }
    }

    private async Task RetryAsync()
    {
        _nextFocus = _listHeading;
        await RefreshAsync();
    }

    /// <summary>What the card shows: the committed list merged with live entries, or null while nothing is known.</summary>
    private List<AdminLogEntryView>? Entries =>
        _baseline is null && _live.Count == 0 ? null : Merge(_baseline ?? [], _live);

    protected override async Task OnInitializedAsync()
    {
        _userId = (await LoginService.GetLoggedUser())?.UserId;

        // The hub starts concurrently so entries arriving during the REST read are not missed; the merge keeps them.
        await Task.WhenAll(RefreshAsync(), ConnectHub());
    }

    /// <summary>Paints the stored snapshot, then reads the latest entries and merges them with live ones.</summary>
    internal async Task RefreshAsync()
    {
        var version = _gate.Claim();
        _loadError = null;

        if (_userId is not int userId)
        {
            await RefreshWithoutSnapshotAsync(version);
            return;
        }

        var result = await SnapshotRefreshCoordinator.RunAsync(new SnapshotRefreshRequest<AdminLogsCardSnapshot, List<AdminLogEntryView>>
        {
            Key = SnapshotKey(userId),
            Gate = _gate,
            ClaimedVersion = version,
            ToModel = snapshot => snapshot.UserId == userId ? [.. snapshot.Entries] : null,
            FetchAsync = async () => await FetchMergedAsync(),
            ToSnapshot = entries => ToSnapshot(userId, entries),
            ContentComparer = DisplayedContentComparer.Instance,
            OnSnapshotPainted = PaintStoredAsync,
            OnRefreshed = CommitAsync,
        });

        // A failed read only blocks the card while nothing is on screen.
        if (result.IsBlockingFailure && Entries is null)
        {
            Logger.LogWarning(result.Error, "Failed to load recent admin logs.");
            _loadError = "Failed to load logs.";
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task RefreshWithoutSnapshotAsync(int version)
    {
        try
        {
            var merged = await FetchMergedAsync();
            if (_gate.IsCurrent(version))
                await CommitAsync(merged);
        }
        catch (Exception ex)
        {
            if (_gate.IsCurrent(version) && Entries is null)
            {
                Logger.LogWarning(ex, "Failed to load recent admin logs.");
                _loadError = "Failed to load logs.";
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    /// <summary>Reads the latest entries and merges the live ones as of response time, so the merged list is what gets compared and stored.</summary>
    private async Task<List<AdminLogEntryView>> FetchMergedAsync()
    {
        var latest = await AdminLogsHttpClient.GetLatest(_readLimit);
        return Merge(latest.Select(ToView), _live);
    }

    /// <summary>Merges a hub batch into the render and the stored snapshot.</summary>
    internal async Task ApplyLiveBatchAsync(LogEntryDto[] batch)
    {
        if (batch is null || batch.Length == 0)
            return;

        _live = Merge(_live, batch.Select(ToView));
        _loadError = null;
        UpdateProblems();
        if (!_disposed)
            await InvokeAsync(StateHasChanged);

        if (_userId is not int userId || Entries is not List<AdminLogEntryView> entries)
            return;

        try
        {
            await SnapshotService.SetAsync(SnapshotKey(userId), ToSnapshot(userId, entries));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Live logs rendered but saving the snapshot failed.");
        }
    }

    private static string SnapshotKey(int userId) => $"admin-logs:{userId}";

    private static AdminLogsCardSnapshot ToSnapshot(int userId, List<AdminLogEntryView> entries) =>
        new() { UserId = userId, Entries = entries };

    private static AdminLogEntryView ToView(LogEntryDto entry) =>
        new(entry.Id, entry.TimestampUtc, entry.Level, entry.Category, entry.Message);

    /// <summary>Union by Id, newest first (timestamp, then Id), capped to the read window. Shared by the live and REST paths.</summary>
    private static List<AdminLogEntryView> Merge(IEnumerable<AdminLogEntryView> first, IEnumerable<AdminLogEntryView> second) =>
        first.Concat(second)
            .Where(e => e.Level is LogSeverity.Warning or LogSeverity.Error or LogSeverity.Critical)
            .DistinctBy(e => e.Id)
            .OrderByDescending(e => e.TimestampUtc)
            .ThenByDescending(e => e.Id)
            .Take(_readLimit)
            .ToList();

    private void UpdateProblems()
    {
        if (Entries is not List<AdminLogEntryView> entries)
            return;

        // Entries are already newest first, so each group's first entry also determines its position.
        var groups = entries
            .GroupBy(entry => new ProblemKey(entry.Level, entry.Category, entry.Message))
            .Select(group => new Problem(group.Key, group.First(), group.Count()))
            .ToList();
        _problems = groups.Take(_maxProblems).ToList();
        if (_inspectionRows is null)
            return;

        // Keep the open list in place, even if a problem ages out before the inspector closes.
        var updated = groups.ToDictionary(problem => problem.Key);
        _inspectionRows = _inspectionRows.Select(problem => updated.GetValueOrDefault(problem.Key, problem)).ToList();
    }

    private async Task PaintStoredAsync(List<AdminLogEntryView> stored)
    {
        // Never replace a list already committed (e.g. by a reconnect re-read); live entries are merged in at render time.
        if (_baseline is null)
        {
            _baseline = stored;
            UpdateProblems();
            if (!_disposed)
                await InvokeAsync(StateHasChanged);
        }
    }

    private async Task CommitAsync(List<AdminLogEntryView> merged)
    {
        _baseline = merged;
        _loadError = null;
        UpdateProblems();
        if (!_disposed)
            await InvokeAsync(StateHasChanged);
    }

    private async Task ConnectHub()
    {
        try
        {
            _hubConnection = new HubConnectionBuilder()
                .WithUrl(NavigationManager.ToAbsoluteUri("hubs/admin-logs"), options =>
                {
                    options.AccessTokenProvider = LoginService.GetAccessToken;
                })
                .WithAutomaticReconnect()
                .Build();

            _hubConnection.On<LogEntryDto[]>("LogsAppended", batch => InvokeAsync(() => ApplyLiveBatchAsync(batch)));

            _hubConnection.Reconnected += async _ =>
            {
                if (_hubConnection is not null)
                    await _hubConnection.InvokeAsync("Subscribe");
                // Entries missed while disconnected are recovered by a read that is merged with live ones.
                await InvokeAsync(RefreshAsync);
            };

            await _hubConnection.StartAsync();
            await _hubConnection.InvokeAsync("Subscribe");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to connect to live admin logs.");
            if (!_disposed)
                await InvokeAsync(() => Messages.ShowError(
                    "Live updates for recent problems are unavailable.", RetryLiveAsync, _liveUpdatesStatus));
        }
    }

    private async Task RetryLiveAsync()
    {
        if (_hubConnection is not null)
        {
            await _hubConnection.DisposeAsync();
            _hubConnection = null;
        }

        if (!_disposed)
            await Task.WhenAll(ConnectHub(), RefreshAsync());
    }

    private static string LevelIcon(LogSeverity level) =>
        level == LogSeverity.Warning ? Icons.Material.Filled.Warning : Icons.Material.Filled.Error;

    private static Color LevelColor(LogSeverity level) => level switch
    {
        LogSeverity.Critical => Color.Error,
        LogSeverity.Error => Color.Error,
        LogSeverity.Warning => Color.Warning,
        _ => Color.Default,
    };

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Messages.Settle(_liveUpdatesStatus);
        _gate.Claim();
        if (_hubConnection is not null)
        {
            await _hubConnection.DisposeAsync();
            _hubConnection = null;
        }
    }

    private readonly record struct ProblemKey(LogSeverity Level, string Category, string Message);
    private sealed record Problem(ProblemKey Key, AdminLogEntryView Latest, int Count);

    /// <summary>Compares the retained entries in order, so an unchanged list never repaints or rewrites.</summary>
    private sealed class DisplayedContentComparer : IEqualityComparer<List<AdminLogEntryView>>
    {
        public static DisplayedContentComparer Instance { get; } = new();

        public bool Equals(List<AdminLogEntryView>? x, List<AdminLogEntryView>? y) =>
            x is null || y is null ? x is null && y is null : x.SequenceEqual(y);

        public int GetHashCode(List<AdminLogEntryView> obj) =>
            obj.Aggregate(0, (hash, entry) => HashCode.Combine(hash, entry));
    }
}