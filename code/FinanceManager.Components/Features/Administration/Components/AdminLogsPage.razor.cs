using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Administration.Logging;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.JSInterop;
using System.Globalization;
using System.Text.Json;

namespace FinanceManager.Components.Features.Administration.Components;

public partial class AdminLogsPage : ComponentBase, IAsyncDisposable
{
    private const int _take = 200;
    private IReadOnlyList<LogEntryDto> _page = [];
    private IReadOnlyList<IReadOnlyList<LogEntryDto>> _groups = [];
    private IReadOnlyList<LogEntryDto>? _selected;
    private IReadOnlyList<LogEntryDto>? _shown;
    private int _occurrenceIndex;
    private int _totalCount;
    private int _skip;
    private string _levelFilter = "all";
    private bool _loading = true;
    private string? _loadError;
    private HubConnection? _hubConnection;
    private readonly Dictionary<int, LogSeverity> _pending = [];
    private readonly SideCardPosition _sideCard = new();
    private ElementReference _root;
    private IJSObjectReference? _module;
    private IJSObjectReference? _keyboard;
    private DotNetObjectReference<AdminLogsPage>? _self;
    private bool _disposed;
    private bool _offerRefresh;
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    [Inject] public required AdminLogsHttpClient AdminLogsHttpClient { get; set; }
    [Inject] public required NavigationManager NavigationManager { get; set; }
    [Inject] public required ILoginService LoginService { get; set; }
    [Inject] public required IJSRuntime JSRuntime { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }

    private int CurrentPage => (_skip / _take) + 1;
    private bool CanExport => _loadError is null && !_loading && _page.Count > 0;
    private int PendingCount => _pending.Values.Count(MatchesFilter);

    protected override async Task OnInitializedAsync()
    {
        // Subscribing first leaves no gap, but a slow or blocked hub must not hold back the list.
        var connect = ConnectHub();
        var first = await Task.WhenAny(connect, Task.Delay(TimeSpan.FromSeconds(1)));
        if (_disposed)
            return;

        await LoadPageAsync();
        if (first != connect)
            _ = OfferRefreshAfterAsync(connect);
    }

    private async Task OfferRefreshAfterAsync(Task connect)
    {
        await connect;
        await OfferRefreshAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        var module = await JSRuntime.InvokeAsync<IJSObjectReference>("import",
            "./_content/FinanceManager.Components/Features/Administration/Components/AdminLogsPage.razor.js");
        if (_disposed)
        {
            await module.DisposeAsync();
            return;
        }

        var self = DotNetObjectReference.Create(this);
        var keyboard = await module.InvokeAsync<IJSObjectReference>("attach", _root, self);
        if (_disposed)
        {
            await keyboard.InvokeVoidAsync("dispose");
            await keyboard.DisposeAsync();
            await module.DisposeAsync();
            self.Dispose();
            return;
        }

        _module = module;
        _keyboard = keyboard;
        _self = self;
    }

    private async Task LoadPageAsync()
    {
        _loading = true;
        _loadError = null;
        Close();
        // These events were persisted before the request. Batches that arrive while it is in flight
        // stay queued unless the corresponding events are present in the returned page.
        var acknowledged = _skip == 0
            ? _pending.Where(item => MatchesFilter(item.Value)).Select(item => item.Key).ToArray()
            : [];

        try
        {
            var result = await AdminLogsHttpClient.GetPaged(_skip, _take, _levelFilter == "all" ? null : _levelFilter);
            _page = result.Items;
            _groups = AdminLogGroups.Create(_page);
            _totalCount = result.TotalCount;

            foreach (var id in acknowledged)
                _pending.Remove(id);
            if (_skip == 0)
            {
                foreach (var entry in _page)
                    _pending.Remove(entry.Id);
            }
        }
        catch
        {
            _loadError = "Failed to load logs.";
        }
        finally
        {
            _loading = false;
        }
    }

    private Task ChangeLevelAsync(string level)
    {
        if (_loading)
            return Task.CompletedTask;

        _levelFilter = level;
        return ShowNewAsync();
    }

    private Task ShowNewAsync() => GoToPageAsync(0);
    private Task PreviousPageAsync() => GoToPageAsync(Math.Max(0, _skip - _take));
    private Task NextPageAsync() => GoToPageAsync(_skip + _take);

    private void Step(int offset)
    {
        if (_selected is not null)
            _occurrenceIndex = Math.Clamp(_occurrenceIndex + offset, 0, _selected.Count - 1);
    }

    private Task GoToPageAsync(int skip)
    {
        if (_loading)
            return Task.CompletedTask;

        _skip = skip;
        return LoadPageAsync();
    }

    private bool MatchesFilter(LogSeverity level) => _levelFilter switch
    {
        "warning" => level == LogSeverity.Warning,
        "error" => level is LogSeverity.Error or LogSeverity.Critical,
        _ => level is LogSeverity.Warning or LogSeverity.Error or LogSeverity.Critical
    };

    private void Open(IReadOnlyList<LogEntryDto> group)
    {
        _selected = _shown = group;
        _occurrenceIndex = 0;
    }

    private void Close() => _selected = null;

    [JSInvokable]
    public Task CloseFromKeyboardAsync()
    {
        Close();
        return InvokeAsync(StateHasChanged);
    }

    private static string FormatTimestamp(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.ToString(local.Date == DateTime.Today ? "HH:mm:ss" : "d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    private async Task CopyDetailsAsync(LogEntryDto entry)
    {
        try
        {
            var details = JsonSerializer.Serialize(entry, _jsonOptions);
            await JSRuntime.InvokeVoidAsync("navigator.clipboard.writeText", details);
            Messages.Show("Log details copied to clipboard.");
        }
        catch (Exception exception)
        {
            Messages.ShowError($"Could not copy log details: {exception.Message}");
        }
    }

    private async Task ExportPageAsync()
    {
        if (!CanExport)
            return;

        try
        {
            var exportedAtUtc = DateTime.UtcNow;
            var export = new
            {
                exportedAtUtc,
                filter = _levelFilter,
                page = CurrentPage,
                pageSize = _take,
                totalCount = _totalCount,
                items = _page
            };
            var json = JsonSerializer.Serialize(export, _jsonOptions);
            var fileName = $"finance-manager-logs-page-{CurrentPage}-{exportedAtUtc:yyyyMMdd-HHmmss}.json";
            await JSRuntime.InvokeVoidAsync(
                "financeManager.downloadTextFile",
                fileName,
                "application/json",
                json);

            Messages.Show("Current log page exported as JSON.");
        }
        catch (Exception exception)
        {
            Messages.ShowError($"Could not export logs: {exception.Message}");
        }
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

            _hubConnection.On<LogEntryDto[]>("LogsAppended", batch => InvokeAsync(() =>
            {
                if (_disposed)
                    return;

                foreach (var entry in batch)
                {
                    if (_skip != 0 || !_page.Any(loaded => loaded.Id == entry.Id))
                        _pending[entry.Id] = entry.Level;
                }

                StateHasChanged();
            }));

            _hubConnection.Reconnecting += _ => OfferRefreshAsync();
            _hubConnection.Reconnected += async _ =>
            {
                await OfferRefreshAsync();
                if (_hubConnection is not null)
                    await _hubConnection.InvokeAsync("Subscribe");
            };

            await _hubConnection.StartAsync();
            await _hubConnection.InvokeAsync("Subscribe");
        }
        catch
        {
            await OfferRefreshAsync();
        }
    }

    private Task OfferRefreshAsync() => InvokeAsync(() =>
    {
        if (_disposed)
            return;

        _offerRefresh = true;
        StateHasChanged();
    });

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (_keyboard is not null)
        {
            await _keyboard.InvokeVoidAsync("dispose");
            await _keyboard.DisposeAsync();
        }
        _self?.Dispose();
        if (_module is not null)
            await _module.DisposeAsync();
        if (_hubConnection is not null)
            await _hubConnection.DisposeAsync();
    }
}