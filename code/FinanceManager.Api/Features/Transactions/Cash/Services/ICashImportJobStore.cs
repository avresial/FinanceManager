using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;

namespace FinanceManager.Api.Features.Transactions.Cash.Services;

public interface ICashImportJobStore
{
    /// <summary>Creates a job that imports into the owner's pool of one currency, with no account.</summary>
    Guid CreateOwnerJob(int userId, int currencyId, int totalEntries);

    /// <summary>The target fixed when the job was created. False when the job does not exist or belongs to someone else.</summary>
    bool TryGetCurrencyId(Guid jobId, int userId, out int currencyId);

    /// <summary>
    /// Marks a day's conflicts unresolved again after its decision could not be saved, so it can be retried, and moves a job
    /// that resolving had finished back to waiting (still running) or completed with conflicts (worker done).
    /// </summary>
    bool TryReopenDay(Guid jobId, int userId, DateTime day);
    bool TrySetRunning(Guid jobId);
    bool TryUpdateProgress(Guid jobId, int processedEntries, int imported, int failed);
    /// <summary>
    /// Records one conflicting day: its actionable conflicts are added and returned, and the file's rows of that day
    /// (exact matches included) are kept for a later replacement. Empty when the job does not exist.
    /// </summary>
    IReadOnlyList<ImportJobConflict> TryAddDayConflicts(Guid jobId, IReadOnlyList<ImportConflict> dayConflicts);
    bool TryMarkCompleted(Guid jobId, ImportResult result);
    bool TryMarkFailed(Guid jobId, string error);
    bool TryGetStatus(Guid jobId, int userId, out CurrencyImportJobStatusDto? status);
    bool CanAccessJob(Guid jobId, int userId);
    /// <summary>
    /// Resolves every open conflict of one UTC day to one side. False when the job or the day's conflicts are not found.
    /// <paramref name="newlyResolved"/> is true when this call resolved the day, so a failed save can reopen it; a repeated
    /// decision stays a no-op. <paramref name="replacement"/> holds the file's rows of that day when this call resolved it
    /// to the imported side, and is null otherwise.
    /// </summary>
    bool TryResolveDay(Guid jobId, int userId, DateTime day, bool pickImported, out bool newlyResolved, out IReadOnlyList<CurrencyEntryImport>? replacement);
}