using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Application.TransactionRules;
using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Transactions.Import;

public class CashImportService(ITransactionEntryRepository<CashEntry> currencyAccountEntryRepository,
    ImportEntryLimitValidator importEntryLimitValidator, IAtomicOperation atomicOperation, ILogger<CashImportService> logger,
    ITransactionRuleService? transactionRuleService = null) : ICashImportService
{
    public async Task<ImportResult> ImportOwnerEntries(
        int userId,
        int currencyId,
        IEnumerable<CurrencyEntryImport> entries,
        CancellationToken cancellationToken,
        Func<IReadOnlyList<ImportConflict>, Task>? onConflicts = null,
        Func<int, int, int, Task>? onProgress = null)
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
        int processed = 0;
        int reported = 0;
        var pending = new List<CashEntry>();
        var errors = new List<string>();
        var unconfirmed = new List<CashEntry>();
        var conflicts = new List<ImportConflict>();

        var existingEntries = await currencyAccountEntryRepository
                .GetByOwner(userId, currencyId, DateTime.SpecifyKind(minDay, DateTimeKind.Utc),
                    DateTime.SpecifyKind(maxDay.AddDays(1).AddTicks(-1), DateTimeKind.Utc), cancellationToken)
                .ToListAsync(cancellationToken);
        var importsByDay = entryList
            .GroupBy(x => x.PostingDate.Date)
            .ToDictionary(g => g.Key, g => g.ToList());
        // Pairing falls back to position, so both sides are ordered the same way here and in ReplaceOwnerDays: imports by
        // time in file order (the stable sort above), saved rows by time then id. The resolver submits rows in file order.
        var existingByDay = existingEntries
            .OrderBy(e => e.PostingDate)
            .ThenBy(e => e.EntryId)
            .GroupBy(e => e.PostingDate.Date)
            .ToDictionary(g => g.Key, g => g.ToList());
        var transactionRuleApplication = transactionRuleService is null
            ? null
            : await transactionRuleService.LoadApplicationAsync(userId, cancellationToken);

        for (var day = maxDay; day >= minDay; day = day.AddDays(-1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!importsByDay.TryGetValue(day, out var importsThisDay)) continue;
            var existingThisDay = existingByDay.GetValueOrDefault(day) ?? [];

            // The same pairing as ReplaceOwnerDays, so the rows flagged here are the rows keeping the imported side changes.
            var pairing = ImportConflictDetector.Pair(
                importsThisDay, existingThisDay, ImportKey, ExistingKey, ImportDetail, ExistingDetail);

            // Only a real overlap needs review; unrelated rows already on the day never block an import.
            if (pairing.Pairs.Count != 0)
            {
                var dailyConflicts = Compare(pairing, existingThisDay);
                conflicts.AddRange(dailyConflicts);

                if (onConflicts is not null)
                    await onConflicts(dailyConflicts);

                processed += importsThisDay.Count;
                await ReportProgress();
                continue;
            }

            foreach (var import in importsThisDay)
            {
                try
                {
                    if (import.PostingDate.Kind != DateTimeKind.Utc)
                        throw new Exception($"Date kind of this entry posting date: {import.PostingDate}, value change: {import.ValueChange} is not UTC - {import.PostingDate.Kind}");

                    var newEntry = NewEntry(userId, currencyId, import);
                    transactionRuleApplication?.ApplyTo(newEntry);
                    pending.Add(newEntry);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Currency account import cancelled.");
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    processed++;
                    failed++;
                    errors.Add($"Cancellation while importing entry with date {import.PostingDate}.");
                    logger.LogDebug(ex, "Currency account import entry cancelled or timed out for {PostingDate}; marking it failed.", import.PostingDate);
                }
                catch (Exception ex)
                {
                    processed++;
                    failed++;
                    errors.Add(ex.Message);
                }

                // Days are small, so rows are collected over many of them before each save.
                if (pending.Count == ImportBatchSaver.BatchSize)
                    await SavePending();
            }
        }

        await SavePending();
        // One message for all of them, and the last one, because the import page shows only the last error.
        if (unconfirmed.Count != 0)
            errors.Add(UnconfirmedMessage(unconfirmed));
        await ReportProgress();

        return new(imported, failed, errors, conflicts);

        async Task SavePending()
        {
            if (pending.Count == 0) return;
            var batch = pending;
            pending = [];
            await ImportBatchSaver.SaveAsync(batch, Save, OnFinished, cancellationToken);
        }

        async Task Save(IReadOnlyList<CashEntry> batch)
        {
            if (!await currencyAccountEntryRepository.Add(batch, cancellationToken))
                throw new EntriesNotAddedException();
        }

        async Task OnFinished(IReadOnlyList<CashEntry> batch, Exception? failure)
        {
            processed += batch.Count;
            if (failure is null)
            {
                imported += batch.Count;
            }
            else
            {
                failed += batch.Count;
                if (failure is EntriesNotAddedException)
                    errors.AddRange(batch.Select(entry => $"Failed to import entry with date {entry.PostingDate}."));
                else if (failure is TransactionBatchRejectedException rejected)
                    errors.AddRange(batch.Select(entry => RejectedMessage(entry, rejected.IsTemporary)));
                else
                    unconfirmed.AddRange(batch);
                logger.LogDebug(failure, "{EntryCount} imported currency entries could not be saved.", batch.Count);
            }

            await ReportProgress();
        }

        async Task ReportProgress()
        {
            if (onProgress is null || reported == processed) return;
            reported = processed;
            await onProgress(processed, imported, failed);
        }
    }

    public async Task<CashDaysReplacement> ReplaceOwnerDays(int userId, int currencyId, IReadOnlyCollection<CurrencyEntryImport> fileRows,
        IReadOnlyDictionary<DateOnly, string> reviewedDays, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileRows);
        ArgumentNullException.ThrowIfNull(reviewedDays);
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (fileRows.Count == 0)
            return new(true, []);

        if (fileRows.Any(row => row.PostingDate.Kind != DateTimeKind.Utc))
        {
            logger.LogError("Could not replace imported days: a posting date is not UTC.");
            return new(false, []);
        }

        bool withinPlan;
        List<ImportConflict> outdated = [];
        try
        {
            // The check, the compare and the writes see the same saved rows: a change in between is caught by the database,
            // and the operation runs again on the changed rows.
            withinPlan = await atomicOperation.ExecuteSerializableAsync(async token =>
            {
                outdated = [];
                // Per day, saved rows that pair with a file row stay untouched (keeping their labels and descriptions);
                // only saved rows missing from the file are deleted and only the file's unpaired rows are inserted.
                List<long> toDelete = [];
                List<CurrencyEntryImport> toAdd = [];
                var days = fileRows.GroupBy(row => row.PostingDate.Date).ToList();
                var saved = (await currencyAccountEntryRepository.GetByOwnerDays(userId,
                    days.Select(day => (currencyId, day.Key)).ToList(), token)).ToLookup(entry => entry.PostingDate.Date);
                foreach (var day in days)
                {
                    var existing = saved[day.Key].ToList();
                    var pairing = ImportConflictDetector.Pair(
                        [.. day.OrderBy(row => row.PostingDate)], [.. existing.OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)], ImportKey, ExistingKey, ImportDetail, ExistingDetail);
                    if (pairing.UnpairedImports.Count == 0 && pairing.UnpairedExisting.Count == 0)
                        continue;

                    if (reviewedDays.GetValueOrDefault(DateOnly.FromDateTime(day.Key)) != SavedEntriesFingerprint.Of(existing))
                        outdated.AddRange(Compare(pairing, existing));
                    toDelete.AddRange(pairing.UnpairedExisting.Select(entry => entry.EntryId));
                    toAdd.AddRange(pairing.UnpairedImports);
                }

                if (outdated.Count != 0 || (toDelete.Count == 0 && toAdd.Count == 0))
                    return true;

                // The plan covers what the change adds on top of the rows it removes.
                if (toAdd.Count > toDelete.Count && !await importEntryLimitValidator.IsWithinPlanLimit(userId, toAdd.Count - toDelete.Count))
                    return false;

                var ruleApplication = transactionRuleService is null || toAdd.Count == 0
                    ? null
                    : await transactionRuleService.LoadApplicationAsync(userId, token);
                var newEntries = toAdd.Select(row =>
                {
                    var entry = NewEntry(userId, currencyId, row);
                    ruleApplication?.ApplyTo(entry);
                    return entry;
                }).ToList();

                if (toDelete.Count != 0)
                    await currencyAccountEntryRepository.DeleteByOwner(userId, toDelete, token);
                foreach (var batch in newEntries.Chunk(ImportBatchSaver.BatchSize))
                    if (!await currencyAccountEntryRepository.Add(batch, token))
                        throw new InvalidOperationException("Could not save the imported entries.");

                return true;
            }, cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Replacing imported currency days cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error replacing imported currency days.");
            return new(false, []);
        }

        // Outside the catch above, so the caller can answer a plan-limit breach as a bad request.
        if (!withinPlan)
            throw new InvalidOperationException(ImportEntryLimitValidator.LimitExceededMessage);
        return new(outdated.Count == 0, outdated);
    }

    // Every saved row of the day is in the result, paired or not, so the review and its fingerprint cover the same rows.
    private static List<ImportConflict> Compare(
        (List<(CurrencyEntryImport Import, CashEntry Existing)> Pairs, List<CurrencyEntryImport> UnpairedImports, List<CashEntry> UnpairedExisting) pairing,
        IReadOnlyCollection<CashEntry> existing) =>
    [
        .. pairing.Pairs.Select(x => new ImportConflict(x.Import, x.Existing, "Exact match")),
        .. pairing.UnpairedImports.Select(x => new ImportConflict(
            x,
            null,
            "Import not found in existing",
            ExistingMatchCount: existing.Count(e => ExistingKey(e) == ImportKey(x)))),
        // Rows the owner has that the file does not: keeping the imported side removes them.
        .. pairing.UnpairedExisting.Select(x => new ImportConflict(null, x, "Existing not found in import")),
    ];

    // The repository answered that it did not take the entries.
    private sealed class EntriesNotAddedException : Exception;

    private static string RejectedMessage(CashEntry entry, bool isTemporary) =>
        $"Could not save the entry with date {entry.PostingDate} and value change {entry.ValueChange}: " + (isTemporary
            ? "the database was busy or did not answer in time. Import the file again to add it."
            : "the database did not accept its data. Check its description, contractor and amount.");

    // Any other failure can come after the commit, so these entries may be stored.
    private static string UnconfirmedMessage(IReadOnlyList<CashEntry> entries)
    {
        var subject = entries is [var entry]
            ? $"The entry with date {entry.PostingDate} and value change {entry.ValueChange}"
            : $"{entries.Count} entries with dates from {entries.Min(x => x.PostingDate)} to {entries.Max(x => x.PostingDate)}";
        return $"{subject} may have been saved, but this could not be confirmed. Import the file again to check: entries already saved with the same date and amount are not added twice.";
    }

    private static CashEntry NewEntry(int userId, int currencyId, CurrencyEntryImport import) =>
        new(0, ImportDateNormalizer.ToSecond(import.PostingDate), import.ValueChange)
        {
            UserId = userId,
            CurrencyId = currencyId,
            Description = import.Description ?? string.Empty,
            ContractorDetails = import.ContractorDetails,
            Labels = []
        };

    // Currency entries are compared on posting date (second precision) and value change.
    private static (DateTime Date, decimal ValueChange) ImportKey(CurrencyEntryImport import) =>
        (ImportDateNormalizer.ToSecond(import.PostingDate), import.ValueChange);

    private static (DateTime Date, decimal ValueChange) ExistingKey(CashEntry entry) =>
        (ImportDateNormalizer.ToSecond(entry.PostingDate), entry.ValueChange);

    // Among rows with the same key, the ones with the same description and contractor pair first.
    private static (string Description, string Contractor) ImportDetail(CurrencyEntryImport import) =>
        (import.Description ?? string.Empty, import.ContractorDetails ?? string.Empty);

    private static (string Description, string Contractor) ExistingDetail(CashEntry entry) =>
        (entry.Description ?? string.Empty, entry.ContractorDetails ?? string.Empty);
}