using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Imports;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Transactions.Import;

public class BondImportService(
    ITransactionEntryRepository<BondEntry> bondAccountEntryRepository,
    ImportEntryLimitValidator importEntryLimitValidator,
    IAtomicOperation atomicOperation,
    ICacheInvalidator cacheInvalidator,
    ILogger<BondImportService> logger) : IBondImportService
{
    // Keep each persistence operation bounded so a large import can make progress across
    // independently committed batches and does not create an unbounded EF change tracker.
    private const int _persistenceBatchSize = 500;

    public async Task<BondImportResult> ImportOwnerEntries(int userId, IEnumerable<BondEntryImport> entries, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        ArgumentNullException.ThrowIfNull(entries);
        cancellationToken.ThrowIfCancellationRequested();

        var entryList = entries.OrderBy(e => e.PostingDate).ToList();
        if (entryList.Count == 0)
            return new(0, 0, [], []);

        await importEntryLimitValidator.EnsureWithinPlanLimit(userId, entryList.Count);

        var minDay = entryList.Min(x => x.PostingDate).Date;
        var maxDay = entryList.Max(x => x.PostingDate).Date;

        int imported = 0;
        int failed = 0;
        var errors = new List<string>();
        var conflicts = new List<BondImportConflict>();
        var reviewedDays = new List<BondImportReviewedDay>();

        var existingEntries = await GetOwnerEntries(userId, entryList.Select(x => x.BondDetailsId), minDay, maxDay, cancellationToken);
        var importsByDay = entryList
            .GroupBy(x => (Day: x.PostingDate.Date, Partition: x.BondDetailsId))
            .ToDictionary(g => g.Key, g => g.ToList());
        // Pairing falls back to position, so both sides are ordered the same way here and in ReplaceOwnerDays: imports by
        // time in file order (the stable sort above), saved rows by time then id. The resolver submits rows in file order.
        var existingByDay = existingEntries
            .OrderBy(e => e.PostingDate)
            .ThenBy(e => e.EntryId)
            .GroupBy(e => (Day: e.PostingDate.Date, Partition: e.BondDetailsId))
            .ToDictionary(g => g.Key, g => g.ToList());

        // Newest day first, as before; within a day, one review group per partition.
        foreach (var group in importsByDay.OrderByDescending(g => g.Key.Day).ThenBy(g => g.Key.Partition))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var importsThisDay = group.Value;
            var existingThisDay = existingByDay.GetValueOrDefault(group.Key) ?? [];

            // The same pairing as ReplaceOwnerDays, so the rows flagged here are the rows keeping the imported side changes.
            var pairing = ImportConflictDetector.Pair(
                importsThisDay, existingThisDay, ImportKey, ExistingKey, ImportDetail, ExistingDetail);

            // Only a real overlap needs review; unrelated rows already on the day never block an import.
            if (pairing.Pairs.Count != 0)
            {
                conflicts.AddRange(Compare(pairing, existingThisDay));
                reviewedDays.Add(new(DateOnly.FromDateTime(group.Key.Day), group.Key.Partition, SavedEntriesFingerprint.Of(existingThisDay)));
                continue;
            }

            var entriesToInsert = new List<BondEntry>(importsThisDay.Count);
            foreach (var import in importsThisDay)
            {
                try
                {
                    if (import.PostingDate.Kind != DateTimeKind.Utc)
                        throw new Exception($"Date kind of this entry posting date: {import.PostingDate}, value change: {import.ValueChange} is not UTC - {import.PostingDate.Kind}");

                    entriesToInsert.Add(NewEntry(userId, import));
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Bond account import cancelled.");
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    failed++;
                    errors.Add($"Cancellation while importing entry with date {import.PostingDate}.");
                    logger.LogDebug(ex, "Bond account import entry cancelled or timed out for {PostingDate}; marking it failed.", import.PostingDate);
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add(ex.Message);
                }
            }

            foreach (var batch in entriesToInsert.Chunk(_persistenceBatchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batchList = batch.ToList();
                try
                {
                    var added = await bondAccountEntryRepository.Add(batchList, cancellationToken);

                    if (added)
                    {
                        imported += batchList.Count;
                    }
                    else
                    {
                        failed += batchList.Count;
                        errors.AddRange(batchList.Select(entry => $"Failed to import entry with date {entry.PostingDate}."));
                    }
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Bond account import cancelled.");
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    failed += batchList.Count;
                    errors.AddRange(batchList.Select(entry => $"Cancellation while importing entry with date {entry.PostingDate}."));
                    logger.LogDebug(ex, "Bond account import entries cancelled or timed out; marking them failed.");
                }
                catch (Exception ex)
                {
                    failed += batchList.Count;
                    errors.AddRange(batchList.Select(_ => ex.Message));
                }
            }
        }

        return new(imported, failed, errors, conflicts) { ReviewedDays = reviewedDays };
    }

    public async Task<BondImportResult> ReplaceOwnerDays(int userId, IEnumerable<BondEntryImport> fileRows,
        IReadOnlyCollection<BondImportReviewedDay> reviewedDays, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileRows);
        ArgumentNullException.ThrowIfNull(reviewedDays);
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<string>();
        var failed = 0;
        var partitions = new List<(DateTime Day, int BondDetailsId, List<BondEntryImport> Rows)>();
        foreach (var partition in fileRows.GroupBy(row => (Day: row.PostingDate.Date, row.BondDetailsId)))
        {
            var rows = partition.ToList();
            var invalid = rows.Where(row => row.PostingDate.Kind != DateTimeKind.Utc).ToList();
            if (invalid.Count == 0)
            {
                partitions.Add((partition.Key.Day, partition.Key.BondDetailsId, rows));
                continue;
            }

            // A partition with an unusable row is left untouched, so a day is never replaced by only part of the file.
            failed += rows.Count;
            errors.AddRange(invalid.Select(row => $"Date kind of this entry posting date: {row.PostingDate}, value change: {row.ValueChange} is not UTC - {row.PostingDate.Kind}"));
        }

        if (partitions.Count == 0)
            return new(0, failed, errors, []);

        var plannedAdds = 0;
        List<BondImportConflict> outdated = [];
        List<BondImportReviewedDay> outdatedDays = [];
        BondReplaceOutcome outcome;
        try
        {
            // The check, the compare and the writes see the same saved rows: a change in between is caught by the database,
            // and the operation runs again on the changed rows.
            outcome = await atomicOperation.ExecuteSerializableAsync(async token =>
            {
                outdated = [];
                outdatedDays = [];
                plannedAdds = 0;
                // Per (day, definition), saved rows that pair with a file row stay untouched (keeping their labels and
                // descriptions); only saved rows missing from the file are deleted and only unpaired file rows inserted.
                List<long> toDelete = [];
                List<BondEntryImport> toAdd = [];
                var saved = (await bondAccountEntryRepository.GetByOwnerDays(userId,
                    partitions.Select(partition => (partition.BondDetailsId, partition.Day)).ToList(), token))
                    .ToLookup(entry => (entry.PostingDate.Date, entry.BondDetailsId));
                foreach (var (day, bondDetailsId, rows) in partitions)
                {
                    var existing = saved[(day, bondDetailsId)].ToList();
                    var pairing = ImportConflictDetector.Pair(
                        [.. rows.OrderBy(row => row.PostingDate)], [.. existing.OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)], ImportKey, ExistingKey, ImportDetail, ExistingDetail);
                    if (pairing.UnpairedImports.Count == 0 && pairing.UnpairedExisting.Count == 0)
                        continue;

                    BondImportReviewedDay current = new(DateOnly.FromDateTime(day), bondDetailsId, SavedEntriesFingerprint.Of(existing));
                    if (!reviewedDays.Contains(current))
                    {
                        outdated.AddRange(Compare(pairing, existing));
                        outdatedDays.Add(current);
                    }
                    toDelete.AddRange(pairing.UnpairedExisting.Select(entry => entry.EntryId));
                    toAdd.AddRange(pairing.UnpairedImports);
                }

                if (outdatedDays.Count != 0)
                    return BondReplaceOutcome.Outdated;

                plannedAdds = toAdd.Count;
                if (toDelete.Count == 0 && toAdd.Count == 0)
                    return BondReplaceOutcome.NothingToChange;

                // The plan covers what the change adds on top of the rows it removes.
                if (toAdd.Count > toDelete.Count && !await importEntryLimitValidator.IsWithinPlanLimit(userId, toAdd.Count - toDelete.Count))
                    return BondReplaceOutcome.OverPlan;

                if (toDelete.Count != 0)
                    await bondAccountEntryRepository.DeleteByOwner(userId, toDelete, token);
                foreach (var batch in toAdd.Chunk(_persistenceBatchSize))
                    if (!await bondAccountEntryRepository.Add(batch.Select(row => NewEntry(userId, row)).ToList(), token))
                        throw new InvalidOperationException("Could not save the imported entries.");

                return BondReplaceOutcome.Saved;
            }, cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Replacing imported bond days cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error replacing imported bond days.");
            errors.Add(ex.Message);
            return new(0, failed + plannedAdds, errors, []);
        }

        switch (outcome)
        {
            case BondReplaceOutcome.OverPlan:
                // Outside the catch above, so the caller can answer a plan-limit breach as a bad request.
                throw new InvalidOperationException(ImportEntryLimitValidator.LimitExceededMessage);
            case BondReplaceOutcome.Outdated:
                return new(0, failed, errors, outdated) { ReviewedDays = outdatedDays };
            case BondReplaceOutcome.NothingToChange:
                return new(0, failed, errors, []);
            default:
                // The repository invalidates inside the transaction; invalidate again once the change is committed so a read
                // in between cannot leave stale values cached. A committed write must invalidate even when the request is cancelled.
                await cacheInvalidator.InvalidateUser(userId, CancellationToken.None);
                return new(plannedAdds, failed, errors, []);
        }
    }

    private enum BondReplaceOutcome { NothingToChange, Outdated, OverPlan, Saved }

    // Every saved row of the day is in the result, paired or not, so the review and its fingerprint cover the same rows.
    private static IEnumerable<BondImportConflict> Compare(
        (List<(BondEntryImport Import, BondEntry Existing)> Pairs, List<BondEntryImport> UnpairedImports, List<BondEntry> UnpairedExisting) pairing,
        IReadOnlyCollection<BondEntry> existing) =>
    [
        .. pairing.Pairs.Select(x => new BondImportConflict(x.Import, x.Existing, "Exact match")),
        .. pairing.UnpairedImports.Select(x => new BondImportConflict(
            x,
            null,
            "Import not found in existing",
            ExistingMatchCount: existing.Count(e => ExistingKey(e) == ImportKey(x)))),
        // Rows the owner has that the file does not: keeping the imported side removes them.
        .. pairing.UnpairedExisting.Select(x => new BondImportConflict(null, x, "Existing not found in import")),
    ];

    // The owner's rows of each named bond definition between the first and last UTC day, whatever their link.
    private async Task<List<BondEntry>> GetOwnerEntries(
        int userId, IEnumerable<int> bondDetailsIds, DateTime minDay, DateTime maxDay, CancellationToken cancellationToken)
    {
        var start = DateTime.SpecifyKind(minDay, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(maxDay.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
        List<BondEntry> entries = [];
        foreach (var bondDetailsId in bondDetailsIds.Distinct())
            entries.AddRange(await bondAccountEntryRepository.GetByOwner(userId, bondDetailsId, start, end, cancellationToken).ToListAsync(cancellationToken));
        return entries;
    }

    private static BondEntry NewEntry(int userId, BondEntryImport import) =>
        new(0, ImportDateNormalizer.ToSecond(import.PostingDate), import.ValueChange, import.BondDetailsId)
        {
            UserId = userId,
            Description = import.Description
        };

    private static string ImportDetail(BondEntryImport import) => import.Description ?? string.Empty;

    private static string ExistingDetail(BondEntry entry) => entry.Description ?? string.Empty;

    // Bond entries are compared on posting date (second precision), value change and bond details.
    private static (DateTime Date, decimal ValueChange, int BondDetailsId) ImportKey(BondEntryImport import) =>
        (ImportDateNormalizer.ToSecond(import.PostingDate), import.ValueChange, import.BondDetailsId);

    private static (DateTime Date, decimal ValueChange, int BondDetailsId) ExistingKey(BondEntry entry) =>
        (ImportDateNormalizer.ToSecond(entry.PostingDate), entry.ValueChange, entry.BondDetailsId);
}