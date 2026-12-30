using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Transactions.Import.Services;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;

namespace FinanceManager.Api.Features.Transactions.Investments.Services;

// Cash jobs carry currency and SignalR progress state. Investment jobs share the channel and keep their own review data.
public sealed class InvestmentImportJobs(
    IServiceScopeFactory scopes,
    IMemoryCache cache,
    ILogger<InvestmentImportJobs> logger,
    IGuestSessionStore guestSessions) : BackgroundService
{
    private static readonly TimeSpan _resultRetention = TimeSpan.FromHours(1);
    private readonly ImportJobChannel<Work> _channel = new();

    // A completed job can await user review without holding a slot in the worker queue.
    private readonly ConcurrentDictionary<int, byte> _activeOwners = new();

    public StartOutcome Start(int owner, int? guest, IReadOnlyList<InvestmentTradeImportRow> rows, out Guid id)
    {
        id = Guid.Empty;
        if (!_activeOwners.TryAdd(owner, 0))
            return StartOutcome.OwnerBusy;

        var job = new Job(Guid.NewGuid(), owner, guest);
        var key = CacheKey(job.Id);
        cache.Set(key, job);
        if (_channel.TryQueueJob(new(job, rows, null, null)))
        {
            id = job.Id;
            return StartOutcome.Queued;
        }

        cache.Remove(key);
        _activeOwners.TryRemove(owner, out _);
        return StartOutcome.QueueFull;
    }

    public InvestmentImportJobStatus? GetStatus(int owner, Guid id)
    {
        var job = Find(owner, id);
        if (job is null)
            return null;

        lock (job)
        {
            var result = job.Result;
            return new(id, !job.IsRunning, result?.Imported ?? 0, result?.Failed ?? 0, result?.ExactMatches ?? 0,
                result?.SkippedConflicts ?? 0, result?.Errors ?? [], job.IsRunning
                    ? []
                    : result?.Conflicts.Select(x => new InvestmentImportConflict(x.Trade.Row, x.ExistingOccurrences)).ToList() ?? []);
        }
    }

    public ResolutionOutcome Resolve(int owner, Guid id, IReadOnlySet<int> selectedRows)
    {
        var job = Find(owner, id);
        if (job is null)
            return ResolutionOutcome.NotFound;

        lock (job)
        {
            if (job.IsRunning || job.Result is not { Conflicts.Count: > 0 } result)
                return ResolutionOutcome.NoPendingConflicts;
            if (!selectedRows.IsSubsetOf(result.Conflicts.Select(x => x.Trade.Row.RowNumber)))
                return ResolutionOutcome.InvalidSelection;
            if (!_activeOwners.TryAdd(owner, 0))
                return ResolutionOutcome.OwnerBusy;
            if (!_channel.TryQueueJob(new(job, null, result, selectedRows)))
            {
                _activeOwners.TryRemove(owner, out _);
                return ResolutionOutcome.QueueFull;
            }

            job.IsRunning = true;
            // Drop the review-retention expiry while the resolution runs, so a long queue cannot evict a job that is still working.
            cache.Set(CacheKey(job.Id), job);
            return ResolutionOutcome.Queued;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Use the same single-reader queue for admission and resolution so jobs cannot race each other's duplicate checks.
        await foreach (var work in _channel.ReadAll(stoppingToken))
        {
            var job = work.Job;
            InvestmentTradeImportService.Result? result = null;
            try
            {
                using var guestUse = job.Guest is int session ? guestSessions.TryUse(session) : null;
                if (job.Guest is not null && guestUse is null)
                    throw new InvalidOperationException("The demo session has ended.");

                using var scope = scopes.CreateScope();
                if (job.Guest is int guest)
                    scope.ServiceProvider.GetRequiredService<IGuestSessionAccessor>().SetGuestUserId(guest);

                var service = scope.ServiceProvider.GetRequiredService<InvestmentTradeImportService>();
                result = work.Rows is not null
                    ? await service.ImportAsync(job.Owner, work.Rows, stoppingToken)
                    : await service.ResolveAsync(job.Owner, work.Previous!, work.SelectedRows!, stoppingToken);

                if (result.SaveUnconfirmed || result.Imported > (work.Previous?.Imported ?? 0))
                    await EvaluateAlertsAsync(scope.ServiceProvider, job.Owner, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Investment CSV import job {JobId} failed", job.Id);
                const string error = "The import could not finish. Try again.";
                result = work.Previous is not null
                    ? work.Previous with { Errors = [.. work.Previous.Errors, error] }
                    : new(0, work.Rows!.Count, 0, [error], []);
            }
            finally
            {
                // The owner's slot is freed however the job ends, so one failure can never block later imports. It is freed
                // before completion is published, so a client that sees the job complete can start the next one at once.
                _activeOwners.TryRemove(job.Owner, out _);

                if (result is not null)
                {
                    lock (job)
                    {
                        job.Result = result;
                        job.IsRunning = false;
                        cache.Set(CacheKey(job.Id), job, _resultRetention);
                    }
                }
            }
        }
    }

    private async Task EvaluateAlertsAsync(IServiceProvider services, int owner, CancellationToken ct)
    {
        try
        {
            await services.GetRequiredService<IFinancialAlertService>().EvaluateAlertsAsync(owner, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Investment import committed for {OwnerId}, but alert evaluation failed", owner);
        }
    }

    private Job? Find(int owner, Guid id) =>
        cache.TryGetValue(CacheKey(id), out Job? job) && job?.Owner == owner ? job : null;

    private static (Type, Guid) CacheKey(Guid id) => (typeof(InvestmentImportJobs), id);

    private sealed record Work(Job Job, IReadOnlyList<InvestmentTradeImportRow>? Rows,
        InvestmentTradeImportService.Result? Previous, IReadOnlySet<int>? SelectedRows);

    private sealed class Job(Guid id, int owner, int? guest)
    {
        public Guid Id { get; } = id;
        public int Owner { get; } = owner;
        public int? Guest { get; } = guest;
        public bool IsRunning { get; set; } = true;
        public InvestmentTradeImportService.Result? Result { get; set; }
    }

    public enum StartOutcome { Queued, OwnerBusy, QueueFull }
    public enum ResolutionOutcome { Queued, NotFound, NoPendingConflicts, InvalidSelection, OwnerBusy, QueueFull }
}