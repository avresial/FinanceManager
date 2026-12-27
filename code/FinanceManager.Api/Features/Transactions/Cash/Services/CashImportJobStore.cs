using FinanceManager.Application.Transactions.Import;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using System.Collections.Concurrent;

namespace FinanceManager.Api.Features.Transactions.Cash.Services;

public sealed class CashImportJobStore : ICashImportJobStore
{
    private static readonly TimeSpan _completedJobRetention = TimeSpan.FromHours(5);
    private static readonly TimeSpan _cleanupInterval = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<Guid, CashImportJobState> _jobs = new();
    private readonly object _cleanupGate = new();
    private DateTime _lastCleanupUtc = DateTime.MinValue;

    public Guid CreateOwnerJob(int userId, int currencyId, int totalEntries)
    {
        CleanupExpiredCompletedJobs();

        var jobId = Guid.NewGuid();
        var state = new CashImportJobState(jobId, userId, currencyId, totalEntries);
        _jobs[jobId] = state;
        return jobId;
    }

    public bool TryGetCurrencyId(Guid jobId, int userId, out int currencyId)
    {
        CleanupExpiredCompletedJobs();

        currencyId = default;
        if (!_jobs.TryGetValue(jobId, out var state) || state.UserId != userId)
            return false;

        currencyId = state.CurrencyId;
        return true;
    }

    public bool TryReopenDay(Guid jobId, int userId, DateTime day)
    {
        if (!_jobs.TryGetValue(jobId, out var state) || state.UserId != userId)
            return false;

        lock (state.Gate)
        {
            var reopened = false;
            for (var index = 0; index < state.Conflicts.Count; index++)
            {
                var conflict = state.Conflicts[index];
                if (DayOf(conflict) != day.Date || !conflict.IsResolved)
                    continue;

                state.Conflicts[index] = conflict with { IsResolved = false };
                reopened = true;
            }

            if (!reopened)
                return false;

            state.LastUpdatedUtc = DateTime.UtcNow;
            // Undo the move TryResolveDay made once every conflict was decided, so the tracker keeps offering the day.
            state.Status = state.Status switch
            {
                AsyncImportJobState.Running => AsyncImportJobState.WaitingForResolution,
                AsyncImportJobState.Completed => AsyncImportJobState.CompletedWithConflicts,
                _ => state.Status,
            };
            return true;
        }
    }

    public async Task<IDisposable?> StartDecisions(Guid jobId, CancellationToken cancellationToken)
    {
        if (!_jobs.TryGetValue(jobId, out var state))
            return null;

        await state.Decisions.WaitAsync(cancellationToken);
        return new DecisionTurn(state.Decisions);
    }

    public bool TrySetRunning(Guid jobId)
    {
        CleanupExpiredCompletedJobs();

        if (!_jobs.TryGetValue(jobId, out var state))
            return false;

        lock (state.Gate)
        {
            state.Status = AsyncImportJobState.Running;
            state.LastUpdatedUtc = DateTime.UtcNow;
            return true;
        }
    }

    public bool TryUpdateProgress(Guid jobId, int processedEntries, int imported, int failed)
    {
        CleanupExpiredCompletedJobs();

        if (!_jobs.TryGetValue(jobId, out var state))
            return false;

        lock (state.Gate)
        {
            state.ProcessedEntries = processedEntries;
            state.Imported = imported;
            state.Failed = failed;
            state.LastUpdatedUtc = DateTime.UtcNow;
            return true;
        }
    }

    public IReadOnlyList<ImportJobConflict> TryAddDayConflicts(Guid jobId, IReadOnlyList<ImportConflict> dayConflicts)
    {
        CleanupExpiredCompletedJobs();

        if (dayConflicts.Count == 0 || !_jobs.TryGetValue(jobId, out var state))
            return [];

        lock (state.Gate)
        {
            // Every file row and every saved entry of the day is on one side of a conflict (paired or not); keep both for a replacement.
            foreach (var day in dayConflicts.GroupBy(c => c.DateTime.Date))
            {
                state.ReviewedDays[day.Key] = new(
                    [.. day.Select(c => c.ImportEntry).OfType<CurrencyEntryImport>()],
                    SavedEntriesFingerprint.Of(day.Select(c => c.ExistingEntry).OfType<CashEntry>()));
                state.Conflicts.RemoveAll(conflict => DayOf(conflict) == day.Key);
            }

            List<ImportJobConflict> added = [];
            foreach (var conflict in dayConflicts.Where(c => !c.IsExactMatch))
            {
                state.NextConflictId++;
                var conflictId = $"{jobId:N}-{state.NextConflictId}";
                var withId = conflict with { ConflictId = conflictId };
                var importJobConflict = new ImportJobConflict(conflictId, withId, withId.IsExactMatch);
                state.Conflicts.Add(importJobConflict);
                added.Add(importJobConflict);
            }

            if (added.Count != 0)
            {
                state.Status = state.Status is AsyncImportJobState.Completed or AsyncImportJobState.CompletedWithConflicts
                    ? AsyncImportJobState.CompletedWithConflicts
                    : AsyncImportJobState.WaitingForResolution;
                state.LastUpdatedUtc = DateTime.UtcNow;
            }

            return added;
        }
    }

    public bool TryMarkCompleted(Guid jobId, ImportResult result)
    {
        CleanupExpiredCompletedJobs();

        if (!_jobs.TryGetValue(jobId, out var state))
            return false;

        lock (state.Gate)
        {
            state.ProcessedEntries = state.TotalEntries;
            state.Imported = result.Imported;
            state.Failed = result.Failed;
            state.Errors.Clear();
            state.Errors.AddRange(result.Errors);
            state.Status = state.Conflicts.Any(IsActionableUnresolved)
                ? AsyncImportJobState.CompletedWithConflicts
                : AsyncImportJobState.Completed;
            state.LastUpdatedUtc = DateTime.UtcNow;
            return true;
        }
    }

    public bool TryMarkFailed(Guid jobId, string error)
    {
        CleanupExpiredCompletedJobs();

        if (!_jobs.TryGetValue(jobId, out var state))
            return false;

        lock (state.Gate)
        {
            state.Status = AsyncImportJobState.Failed;
            state.Errors.Add(error);
            state.LastUpdatedUtc = DateTime.UtcNow;
            return true;
        }
    }

    public bool TryGetStatus(Guid jobId, int userId, out CurrencyImportJobStatusDto? status)
    {
        CleanupExpiredCompletedJobs();

        status = null;

        if (!_jobs.TryGetValue(jobId, out var state) || state.UserId != userId)
            return false;

        lock (state.Gate)
        {
            status = ToDto(state);
            return true;
        }
    }

    public bool CanAccessJob(Guid jobId, int userId) =>
        CanAccessJobInternal(jobId, userId);

    public bool TryResolveDay(Guid jobId, int userId, string conflictId, bool pickImported, out bool newlyResolved, out CashImportReviewedDay? replacement)
    {
        CleanupExpiredCompletedJobs();

        newlyResolved = false;
        replacement = null;

        if (!_jobs.TryGetValue(jobId, out var state) || state.UserId != userId)
            return false;

        lock (state.Gate)
        {
            if (state.Conflicts.Find(conflict => conflict.ConflictId == conflictId) is not ImportJobConflict decided)
                return false;

            var day = DayOf(decided);
            for (var index = 0; index < state.Conflicts.Count; index++)
            {
                var conflict = state.Conflicts[index];
                if (DayOf(conflict) != day || conflict.IsResolved)
                    continue;

                state.Conflicts[index] = conflict with { IsResolved = true };
                newlyResolved = true;
            }

            if (!newlyResolved)
                return true;

            if (pickImported)
                replacement = state.ReviewedDays[day];
            state.LastUpdatedUtc = DateTime.UtcNow;

            if (state.Status == AsyncImportJobState.WaitingForResolution && state.Conflicts.All(x => !IsActionable(x) || x.IsResolved))
                state.Status = state.ProcessedEntries >= state.TotalEntries
                    ? AsyncImportJobState.Completed
                    : AsyncImportJobState.Running;

            return true;
        }
    }

    private bool CanAccessJobInternal(Guid jobId, int userId)
    {
        CleanupExpiredCompletedJobs();
        return _jobs.TryGetValue(jobId, out var state) && state.UserId == userId;
    }

    private void CleanupExpiredCompletedJobs()
    {
        var now = DateTime.UtcNow;
        if (now - _lastCleanupUtc < _cleanupInterval)
            return;

        lock (_cleanupGate)
        {
            now = DateTime.UtcNow;
            if (now - _lastCleanupUtc < _cleanupInterval)
                return;

            _lastCleanupUtc = now;
            var expireBefore = now - _completedJobRetention;

            foreach (var pair in _jobs)
            {
                var shouldRemove = false;
                lock (pair.Value.Gate)
                {
                    shouldRemove = IsTerminalState(pair.Value.Status) && pair.Value.LastUpdatedUtc <= expireBefore;
                }

                if (shouldRemove)
                    _jobs.TryRemove(pair.Key, out _);
            }
        }
    }

    private static bool IsTerminalState(AsyncImportJobState status) =>
        status is AsyncImportJobState.Completed or AsyncImportJobState.CompletedWithConflicts or AsyncImportJobState.Failed;

    private static CurrencyImportJobStatusDto ToDto(CashImportJobState state)
    {
        var isCompleted = state.Status is AsyncImportJobState.Completed or AsyncImportJobState.CompletedWithConflicts or AsyncImportJobState.Failed;
        var actionableConflicts = state.Conflicts.Where(IsActionable).ToList();
        var resolvedCount = actionableConflicts.Count(x => x.IsResolved);

        return new CurrencyImportJobStatusDto(
            state.JobId,
            state.Status,
            state.TotalEntries,
            state.ProcessedEntries,
            state.Imported,
            state.Failed,
            actionableConflicts.Count,
            resolvedCount,
            state.Errors.ToList(),
            state.Conflicts.ToList(),
            isCompleted);
    }

    private static bool IsActionable(ImportJobConflict conflict) => !conflict.Conflict.IsExactMatch;

    private static DateTime DayOf(ImportJobConflict conflict) => conflict.Conflict.DateTime.Date;

    private static bool IsActionableUnresolved(ImportJobConflict conflict) => IsActionable(conflict) && !conflict.IsResolved;

    private sealed class DecisionTurn(SemaphoreSlim decisions) : IDisposable
    {
        public void Dispose() => decisions.Release();
    }

    private sealed class CashImportJobState(Guid jobId, int userId, int currencyId, int totalEntries)
    {
        public Guid JobId { get; } = jobId;
        public int UserId { get; } = userId;
        public int CurrencyId { get; } = currencyId;
        public int TotalEntries { get; } = totalEntries;

        public object Gate { get; } = new();
        public SemaphoreSlim Decisions { get; } = new(1, 1);

        public AsyncImportJobState Status { get; set; } = AsyncImportJobState.Queued;
        public int ProcessedEntries { get; set; }
        public int Imported { get; set; }
        public int Failed { get; set; }
        public int NextConflictId { get; set; }
        public List<string> Errors { get; } = [];
        public List<ImportJobConflict> Conflicts { get; } = [];
        public Dictionary<DateTime, CashImportReviewedDay> ReviewedDays { get; } = [];
        public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    }
}