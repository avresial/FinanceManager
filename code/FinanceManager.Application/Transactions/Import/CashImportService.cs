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
    // Keep each persistence operation bounded so large imports retain partial-failure semantics and
    // do not create an unbounded EF change tracker or provider command batch.
    private const int _persistenceBatchSize = 500;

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
        var errors = new List<string>();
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

            // The same pairing as ResolveConflicts, so the rows flagged here are the rows keeping the imported side changes.
            var (pairs, unpairedImports, unpairedExisting) = ImportConflictDetector.Pair(
                importsThisDay, existingThisDay, ImportKey, ExistingKey, ImportDetail, ExistingDetail);

            // Only a real overlap needs review; unrelated rows already on the day never block an import.
            if (pairs.Count != 0)
            {
                var dailyConflicts = new List<ImportConflict>();
                dailyConflicts.AddRange(pairs.Select(x => new ImportConflict(x.Import, x.Existing, "Exact match")));
                dailyConflicts.AddRange(unpairedImports.Select(x => new ImportConflict(
                    x,
                    null,
                    "Import not found in existing",
                    ExistingMatchCount: existingThisDay.Count(e => ExistingKey(e) == ImportKey(x)))));
                // Rows the owner has that the file does not: keeping the imported side removes them.
                dailyConflicts.AddRange(unpairedExisting.Select(x => new ImportConflict(null, x, "Existing not found in import")));

                conflicts.AddRange(dailyConflicts);

                if (onConflicts is not null)
                    await onConflicts(dailyConflicts);

                processed += importsThisDay.Count;
                if (onProgress is not null)
                    await onProgress(processed, imported, failed);

                continue;
            }

            var entriesToInsert = new List<CashEntry>(importsThisDay.Count);
            foreach (var import in importsThisDay)
            {
                try
                {
                    if (import.PostingDate.Kind != DateTimeKind.Utc)
                        throw new Exception($"Date kind of this entry posting date: {import.PostingDate}, value change: {import.ValueChange} is not UTC - {import.PostingDate.Kind}");

                    var newEntry = NewEntry(userId, currencyId, import);
                    transactionRuleApplication?.ApplyTo(newEntry);
                    entriesToInsert.Add(newEntry);
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Currency account import cancelled.");
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    failed++;
                    errors.Add($"Cancellation while importing entry with date {import.PostingDate}.");
                    logger.LogDebug(ex, "Currency account import entry cancelled or timed out for {PostingDate}; marking it failed.", import.PostingDate);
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
                    var added = await currencyAccountEntryRepository.Add(batchList, cancellationToken);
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
                    logger.LogDebug(ex, "Currency account import batch cancelled.");
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    failed += batchList.Count;
                    errors.AddRange(batchList.Select(entry => $"Cancellation while importing entry with date {entry.PostingDate}."));
                    logger.LogDebug(ex, "Currency account import batch cancelled or timed out.");
                }
                catch (Exception ex)
                {
                    failed += batchList.Count;
                    errors.AddRange(batchList.Select(_ => ex.Message));
                }
            }

            processed += importsThisDay.Count;
            if (onProgress is not null)
                await onProgress(processed, imported, failed);
        }

        return new(imported, failed, errors, conflicts);
    }

    public async Task<bool> ReplaceOwnerDays(int userId, int currencyId, IReadOnlyCollection<CurrencyEntryImport> fileRows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileRows);
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        cancellationToken.ThrowIfCancellationRequested();
        if (fileRows.Count == 0)
            return true;

        if (fileRows.Any(row => row.PostingDate.Kind != DateTimeKind.Utc))
        {
            logger.LogError("Could not replace imported days: a posting date is not UTC.");
            return false;
        }

        bool withinPlan;
        try
        {
            // Reading the saved rows inside the operation keeps the compare and the writes close together, so an
            // overlapping resolve has less room to change the day in between; the writes commit or roll back together.
            withinPlan = await atomicOperation.ExecuteAsync(async token =>
            {
                // Per day, saved rows that pair with a file row stay untouched (keeping their labels and descriptions);
                // only saved rows missing from the file are deleted and only the file's unpaired rows are inserted.
                List<long> toDelete = [];
                List<CurrencyEntryImport> toAdd = [];
                foreach (var day in fileRows.GroupBy(row => row.PostingDate.Date))
                {
                    var existing = await currencyAccountEntryRepository
                        .GetByOwner(userId, currencyId, UtcDay.StartOf(day.Key), UtcDay.EndOf(day.Key), token)
                        .ToListAsync(token);
                    var (_, importsToInsert, existingToDelete) = ImportConflictDetector.Pair(
                        [.. day.OrderBy(row => row.PostingDate)], [.. existing.OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)], ImportKey, ExistingKey, ImportDetail, ExistingDetail);
                    toDelete.AddRange(existingToDelete.Select(entry => entry.EntryId));
                    toAdd.AddRange(importsToInsert);
                }

                if (toDelete.Count == 0 && toAdd.Count == 0)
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
                foreach (var batch in newEntries.Chunk(_persistenceBatchSize))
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
            return false;
        }

        // Outside the catch above, so the caller can answer a plan-limit breach as a bad request.
        if (!withinPlan)
            throw new InvalidOperationException(ImportEntryLimitValidator.LimitExceededMessage);
        return true;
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