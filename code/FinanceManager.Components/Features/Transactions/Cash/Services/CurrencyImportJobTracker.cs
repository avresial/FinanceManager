using FinanceManager.Components.Features.Transactions.Cash.HttpClients;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Import;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Components.Features.Transactions.Cash.Services;

public sealed class CurrencyImportJobTracker(
    CashTransactionsHttpClient importClient,
    NavigationManager navigation,
    ILoginService loginService,
    ILogger<CurrencyImportJobTracker> logger) : IAsyncDisposable
{
    private HubConnection? _hub;
    private CancellationTokenSource? _polling;
    private int _statusGeneration;
    private bool _serverResolutionPending;

    public event Action? Changed;
    public Guid? JobId { get; internal set; }
    public CurrencyImportJobStatusDto? Status { get; private set; }
    public IReadOnlyList<ImportJobConflict> Conflicts { get; private set; } = [];
    public string? Error { get; private set; }

    public async Task StartAsync(Guid jobId)
    {
        await StopAsync();
        JobId = jobId;
        Status = null;
        Conflicts = [];
        Error = null;
        await EnsureHubAsync();
        await _hub!.InvokeAsync("JoinJob", jobId.ToString());
        var generation = _statusGeneration;
        await RefreshAsync();
        if (generation == _statusGeneration)
            StartPolling();
    }

    public async Task ResetAsync()
    {
        await StopAsync();
        JobId = null;
        Status = null;
        Conflicts = [];
        Error = null;
        Changed?.Invoke();
    }

    public void MarkResolved(IReadOnlyCollection<string> conflictIds)
    {
        if (conflictIds.Count == 0) return;
        if (_serverResolutionPending)
        {
            _statusGeneration++;
            if (_polling is null) StartPolling();
        }
        Conflicts = Conflicts.Select(x => conflictIds.Contains(x.ConflictId) ? x with { IsResolved = true } : x).ToList();
        if (Status is not null)
        {
            var count = Conflicts.Count(x => !x.Conflict.IsExactMatch && x.IsResolved);
            Status = Status with { ResolvedConflictCount = Math.Max(Status.ResolvedConflictCount, count) };
        }
        Changed?.Invoke();
    }

    // A GET started before the decision failed can still return a resolved day after the reload.
    public async Task ReloadAfterFailedResolveAsync()
    {
        if (JobId is null) return;

        var generation = ++_statusGeneration;
        StopPolling();
        _serverResolutionPending = true;
        await RefreshAsync();

        if (generation == _statusGeneration && ShouldPoll)
            StartPolling();
    }

    internal bool ApplyServerResolution(CurrencyImportJobStatusDto status)
    {
        if (JobId != status.JobId) return false;
        Status = status;
        Conflicts = MergeConflicts(Conflicts, status.Conflicts, takeServerResolution: true);
        ApplyErrors(status);
        return true;
    }

    internal void Receive(CurrencyImportJobStatusDto status)
    {
        if (ApplyStatus(status)) Changed?.Invoke();
    }

    internal bool ApplyStatus(CurrencyImportJobStatusDto status)
    {
        if (JobId != status.JobId || Status is not null && status.ProcessedEntries < Status.ProcessedEntries) return false;
        Status = status;
        Conflicts = MergeConflicts(Conflicts, status.Conflicts);
        ApplyErrors(status);
        return true;
    }

    private void ApplyErrors(CurrencyImportJobStatusDto status)
    {
        if (status.IsCompleted && status.Failed > 0)
            Error = $"Import completed with {status.Failed} failed entr{(status.Failed == 1 ? "y" : "ies")}.";
        if (status.Errors.Count > 0) Error = status.Errors.LastOrDefault();
    }

    // Polls keep a conflict the client already resolved hidden, so a status read before the decision landed cannot bring it back;
    // after a failed decision the server's resolution is taken as it is, so reopened days show again.
    internal static IReadOnlyList<ImportJobConflict> MergeConflicts(IReadOnlyCollection<ImportJobConflict> current, IReadOnlyCollection<ImportJobConflict> incoming,
        bool takeServerResolution = false)
    {
        var currentById = current.ToDictionary(x => x.ConflictId);
        return [.. incoming.Select(x => !takeServerResolution && currentById.TryGetValue(x.ConflictId, out var old) && old.IsResolved ? x with { IsResolved = true } : x),
            .. current.Where(x => incoming.All(y => y.ConflictId != x.ConflictId))];
    }

    private async Task EnsureHubAsync()
    {
        _hub = new HubConnectionBuilder()
            .WithUrl(navigation.ToAbsoluteUri("hubs/currency-import"), options =>
                options.AccessTokenProvider = loginService.GetAccessToken)
            .WithAutomaticReconnect().Build();
        _hub.On<CurrencyImportJobStatusDto>("ImportStatusUpdated", Receive);
        _hub.On<ImportJobConflict>("ConflictDiscovered", conflict =>
        {
            if (JobId is null || Conflicts.Any(x => x.ConflictId == conflict.ConflictId)) return;
            Conflicts = [.. Conflicts, conflict];
            Changed?.Invoke();
        });
        var hub = _hub;
        hub.Reconnected += _ => RejoinAsync(hub);
        await _hub.StartAsync();
    }

    // The server closes the connection when its access token expires. The new connection is in no job group yet.
    private async Task RejoinAsync(HubConnection hub)
    {
        if (JobId is not Guid jobId || hub != _hub) return;

        try
        {
            await hub.InvokeAsync("JoinJob", jobId.ToString());
        }
        catch (Exception ex)
        {
            // Polling still brings the status.
            logger.LogDebug(ex, "Unable to rejoin the import job after reconnecting");
        }
    }

    private bool ShouldPoll => _serverResolutionPending || Status?.IsCompleted != true;

    private void StartPolling()
    {
        if (JobId is null) return;

        _polling = new CancellationTokenSource();
        _ = PollAsync(_polling.Token);
    }

    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(ct))
            {
                await RefreshAsync();
                if (!ShouldPoll) break;
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RefreshAsync()
    {
        if (JobId is not Guid jobId) return;
        var generation = _statusGeneration;
        try
        {
            var status = await importClient.GetCurrencyImportStatusAsync(jobId);
            if (status is null || generation != _statusGeneration) return;

            if (_serverResolutionPending && ApplyServerResolution(status))
            {
                _serverResolutionPending = false;
                Changed?.Invoke();
            }
            else
            {
                Receive(status);
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "Unable to refresh import job status"); }
    }

    private void StopPolling()
    {
        _polling?.Cancel();
        _polling?.Dispose();
        _polling = null;
    }

    private async Task StopAsync()
    {
        _statusGeneration++;
        _serverResolutionPending = false;
        StopPolling();
        if (_hub is not null) await _hub.DisposeAsync();
        _hub = null;
    }

    public async ValueTask DisposeAsync()
    {
        JobId = null;
        await StopAsync();
    }
}