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
    public bool StatusUnavailable { get; private set; }
    public bool JobMissing { get; private set; }

    public async Task StartAsync(Guid jobId)
    {
        await StopAsync();
        JobId = jobId;
        Status = null;
        Conflicts = [];
        Error = null;
        StatusUnavailable = false;
        JobMissing = false;
        var generation = _statusGeneration;
        try
        {
            await EnsureHubAsync();
            if (generation == _statusGeneration)
                await _hub!.InvokeAsync("JoinJob", jobId.ToString());
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Unable to join the cash import job. Status polling will continue.");
        }

        if (generation != _statusGeneration)
            return;

        await RefreshAsync();
        if (generation == _statusGeneration && ShouldPoll)
            StartPolling();
    }

    public async Task ResetAsync()
    {
        await StopAsync();
        JobId = null;
        Status = null;
        Conflicts = [];
        Error = null;
        StatusUnavailable = false;
        JobMissing = false;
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
        StatusUnavailable = false;
        Status = status;
        Conflicts = MergeConflicts(Conflicts, status.Conflicts, takeServerResolution: true);
        ApplyErrors(status);
        return true;
    }

    internal void Receive(CurrencyImportJobStatusDto status)
    {
        if (ApplyStatus(status)) Changed?.Invoke();
    }

    internal void ReceiveConflict(ImportJobConflict conflict)
    {
        if (JobId is null || Conflicts.Any(x => x.ConflictId == conflict.ConflictId)) return;
        Conflicts = [.. Conflicts, conflict];
        Changed?.Invoke();
    }

    internal bool ApplyStatus(CurrencyImportJobStatusDto status)
    {
        if (JobId != status.JobId || Status is not null && status.ProcessedEntries < Status.ProcessedEntries) return false;
        StatusUnavailable = false;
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
    // after a failed decision the server's conflicts are taken as they are, so reopened days show again and a replaced comparison is gone.
    internal static IReadOnlyList<ImportJobConflict> MergeConflicts(IReadOnlyCollection<ImportJobConflict> current, IReadOnlyCollection<ImportJobConflict> incoming,
        bool takeServerResolution = false)
    {
        if (takeServerResolution) return [.. incoming];
        if (incoming.Count == 0) return current as IReadOnlyList<ImportJobConflict> ?? [.. current];

        var currentById = current.ToDictionary(x => x.ConflictId);
        return [.. incoming.Select(x => currentById.TryGetValue(x.ConflictId, out var old) && old.IsResolved ? x with { IsResolved = true } : x),
            .. current.Where(x => incoming.All(y => y.ConflictId != x.ConflictId))];
    }

    private async Task EnsureHubAsync()
    {
        _hub = new HubConnectionBuilder()
            .WithUrl(navigation.ToAbsoluteUri("hubs/currency-import"), options =>
                options.AccessTokenProvider = loginService.GetAccessToken)
            .WithAutomaticReconnect().Build();
        _hub.On<CurrencyImportJobStatusDto>("ImportStatusUpdated", Receive);
        _hub.On<ImportJobConflict>("ConflictDiscovered", ReceiveConflict);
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

    private bool ShouldPoll => !JobMissing && (_serverResolutionPending || StatusUnavailable || Status?.IsCompleted != true);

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

    public async Task RefreshAsync()
    {
        if (JobId is not Guid jobId) return;
        var generation = _statusGeneration;
        try
        {
            var status = await importClient.GetCurrencyImportStatusAsync(jobId);
            if (generation != _statusGeneration) return;
            if (status is null)
            {
                JobMissing = true;
                StatusUnavailable = false;
                Status = null;
                Conflicts = [];
                Error = "This import job has expired or is no longer available.";
                Changed?.Invoke();
                return;
            }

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
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Unable to refresh import job status");
            if (generation == _statusGeneration && !StatusUnavailable)
            {
                StatusUnavailable = true;
                Changed?.Invoke();
            }
        }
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