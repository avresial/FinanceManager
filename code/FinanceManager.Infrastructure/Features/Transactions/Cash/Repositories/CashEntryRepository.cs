using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;

public class CashEntryRepository(AppDbContext context) : ITransactionEntryRepository<CashEntry>
{
    private static readonly System.Reflection.PropertyInfo? _entryIdProperty =
        typeof(CashEntry).GetProperty(nameof(CashEntry.EntryId));

    public Task<bool> Add(CashEntry entry, CancellationToken cancellationToken = default) =>
        Add([entry], cancellationToken);

    public async Task<bool> Add(
        IEnumerable<CashEntry> entries,
        CancellationToken cancellationToken = default)
    {
        var entryList = entries as IList<CashEntry> ?? entries.ToList();
        if (entryList.Count == 0) return true;
        if (entryList.Any(e => e.UserId == 0)) return false;

        // Re-resolve already-persisted labels to context-tracked instances in one query so EF reuses the
        // existing rows instead of trying to INSERT detached copies — the guest seeder reads labels via
        // AsNoTracking and attaches them to these new entries. #408
        var existingLabelIds = entryList.SelectMany(e => e.Labels).Where(l => l.Id != 0).Select(l => l.Id).Distinct().ToList();
        var trackedById = existingLabelIds.Count == 0
            ? []
            : await context.FinancialLabels.Where(l => existingLabelIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);

        List<(CashEntry Source, CashEntry Target)> pairs = new(entryList.Count);

        foreach (var entry in entryList)
        {
            CashEntry newEntry = new(0, entry.PostingDate, entry.ValueChange)
            {
                UserId = entry.UserId,
                CurrencyId = entry.CurrencyId,
                Description = entry.Description,
                ContractorDetails = entry.ContractorDetails,
                Labels = entry.Labels.Select(l => l.Id != 0 && trackedById.TryGetValue(l.Id, out var tracked) ? tracked : l).ToList(),
            };

            pairs.Add((entry, newEntry));
            context.CurrencyEntries.Add(newEntry);
        }

        await context.SaveBatchAsync(cancellationToken);
        foreach (var (source, target) in pairs)
        {
            if (source.EntryId == 0 && target.EntryId != 0)
                _entryIdProperty?.SetValue(source, target.EntryId);
        }

        return true;
    }

    public async Task<bool> DeleteByOwner(int userId, long entryId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var entryToDelete = await context.CurrencyEntries.FirstOrDefaultAsync(e => e.UserId == userId && e.EntryId == entryId, cancellationToken);
        if (entryToDelete is null) return false;

        context.CurrencyEntries.Remove(entryToDelete);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> DeleteByOwner(int userId, IReadOnlyCollection<long> entryIds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (entryIds.Count == 0) return 0;

        // Labels are loaded so their join rows are removed with the entries on providers without cascading deletes.
        var entries = await context.CurrencyEntries
            .Include(x => x.Labels)
            .Where(x => x.UserId == userId && entryIds.Contains(x.EntryId))
            .ToListAsync(cancellationToken);
        if (entries.Count == 0) return 0;

        context.CurrencyEntries.RemoveRange(entries);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        return entries.Count;
    }

    public async Task<CashEntry?> GetByOwner(int userId, long entryId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await context.CurrencyEntries
            .AsNoTracking()
            .Include(entry => entry.Labels)
            .FirstOrDefaultAsync(entry => entry.UserId == userId && entry.EntryId == entryId, cancellationToken);
    }

    public async IAsyncEnumerable<CashEntry> GetByOwner(
        int userId,
        int partitionId,
        DateTime startDate,
        DateTime endDate,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        await foreach (var entry in context.CurrencyEntries
            .AsNoTracking()
            .Where(x => x.UserId == userId && x.CurrencyId == partitionId && x.PostingDate >= startDate && x.PostingDate <= endDate)
            .OrderBy(x => x.PostingDate)
            .ThenBy(x => x.EntryId)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken))
        {
            yield return entry;
        }
    }

    public async Task<List<CashEntry>> GetByOwnerDays(int userId, IReadOnlyCollection<(int Partition, DateTime Day)> keys,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var results = new List<CashEntry>();
        foreach (var chunk in keys.Chunk(64))
        {
            Expression<Func<CashEntry, bool>> matches = entry => false;
            foreach (var key in chunk)
            {
                var partition = key.Partition;
                var start = UtcDay.StartOf(key.Day);
                var end = UtcDay.EndOf(key.Day);
                Expression<Func<CashEntry, bool>> clause =
                    entry => entry.CurrencyId == partition && entry.PostingDate >= start && entry.PostingDate <= end;
                matches = Expression.Lambda<Func<CashEntry, bool>>(
                    Expression.OrElse(matches.Body,
                        Expression.Invoke(clause, matches.Parameters[0])),
                    matches.Parameters);
            }
            results.AddRange(await context.CurrencyEntries.AsNoTracking()
                .Where(entry => entry.UserId == userId).Where(matches).ToListAsync(token));
        }
        return results;
    }

    public async Task<(DateTime First, DateTime Last)?> GetPostingDateRangeByOwner(int userId, int partitionId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // The filter pins one owner, so grouping by it yields one group (or none): MIN and MAX come back together in one query.
        var range = await context.CurrencyEntries.AsNoTracking()
            .Where(x => x.UserId == userId && x.CurrencyId == partitionId)
            .GroupBy(x => x.UserId)
            .Select(g => new { First = g.Min(x => x.PostingDate), Last = g.Max(x => x.PostingDate) })
            .SingleOrDefaultAsync(cancellationToken);
        return range is null ? null : (range.First, range.Last);
    }

    public async Task<IReadOnlyDictionary<int, int>> GetEntriesCountPerUser(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0) return new Dictionary<int, int>();

        // The entry carries its owner, so linked and unlinked rows are each counted exactly once.
        var rows = await context.CurrencyEntries.AsNoTracking()
            .Where(entry => userIds.Contains(entry.UserId))
            .GroupBy(entry => entry.UserId)
            .Select(grouped => new { UserId = grouped.Key, Count = grouped.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(x => x.UserId, x => x.Count);
    }

    public async Task<bool> UpdateByOwner(int userId, CashEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var existingEntry = await context.CurrencyEntries.Include(x => x.Labels)
            .FirstOrDefaultAsync(e => e.UserId == userId && e.EntryId == entry.EntryId, cancellationToken);
        if (existingEntry is null) return false;

        var labelIds = entry.Labels.Select(label => label.Id).ToList();
        entry.Labels = await context.FinancialLabels.Where(label => labelIds.Contains(label.Id)).ToListAsync(cancellationToken);
        existingEntry.Update(entry);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> UpdateByOwner(int userId, IReadOnlyCollection<CashEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (entries.Count == 0) return 0;

        try
        {
            return await SaveBatch(userId, entries, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // An entry deleted between the read and the save fails the whole batch. The second attempt reads the entries again
            // and so skips it like any other missing entry. Any other cause fails again and reaches the caller.
            context.ChangeTracker.Clear();
            return await SaveBatch(userId, entries, cancellationToken);
        }
    }

    private async Task<int> SaveBatch(int userId, IReadOnlyCollection<CashEntry> entries, CancellationToken cancellationToken)
    {
        var entryIds = entries.Select(entry => entry.EntryId).ToList();
        var labelIds = entries.SelectMany(entry => entry.Labels).Select(label => label.Id).Distinct().ToList();
        var storedById = await context.CurrencyEntries
            .Include(x => x.Labels)
            .Where(x => x.UserId == userId && entryIds.Contains(x.EntryId))
            .ToDictionaryAsync(x => x.EntryId, cancellationToken);
        var labelsById = await context.FinancialLabels
            .Where(label => labelIds.Contains(label.Id))
            .ToDictionaryAsync(label => label.Id, cancellationToken);

        foreach (var entry in entries)
        {
            if (!storedById.TryGetValue(entry.EntryId, out var stored)) continue;
            stored.Update(entry);
            stored.Labels = [.. entry.Labels.Select(label => labelsById.GetValueOrDefault(label.Id)).OfType<FinancialLabel>().Distinct()];
        }

        // One batched save, so either every entry is updated or none is.
        await context.SaveChangesAsync(cancellationToken);
        // Every save scans all tracked entities, so a caller updating page after page must not accumulate them.
        context.ChangeTracker.Clear();
        return storedById.Count;
    }

    public async Task<int> AddLabels(int userId, IEnumerable<(long entryId, int labelId)> labelAssignments, CancellationToken cancellationToken = default)
    {
        if (userId == 0) return 0;
        var assignments = labelAssignments.ToList();
        if (assignments.Count == 0) return 0;

        var entryIds = assignments.Select(a => a.entryId).Distinct().ToList();
        var labelIds = assignments.Select(a => a.labelId).Distinct().ToList();

        // Fetch all relevant entries and labels at once
        var entries = await context.CurrencyEntries
            .Where(e => e.UserId == userId && entryIds.Contains(e.EntryId))
            .Include(e => e.Labels)
            .ToListAsync(cancellationToken);

        var labels = await context.FinancialLabels
            .Where(l => labelIds.Contains(l.Id))
            .ToListAsync(cancellationToken);

        var entriesById = entries.ToDictionary(e => e.EntryId);
        var labelsById = labels.ToDictionary(l => l.Id);

        int addedCount = 0;

        foreach (var (entryId, labelId) in assignments)
        {
            if (!entriesById.TryGetValue(entryId, out var entry) || !labelsById.TryGetValue(labelId, out var label))
                continue;

            // Only add if not already present
            if (!entry.Labels.Any(l => l.Id == labelId))
            {
                entry.Labels.Add(label);
                addedCount++;
            }
        }

        if (addedCount > 0)
            await context.SaveChangesAsync(cancellationToken);

        return addedCount;
    }

    public async Task<IReadOnlyList<CashEntry>> GetByIds(int userId, IReadOnlyCollection<long> entryIds, CancellationToken cancellationToken = default)
    {
        if (userId == 0 || entryIds.Count == 0)
            return [];

        return await context.CurrencyEntries
            .AsNoTracking()
            .Where(e => e.UserId == userId && entryIds.Contains(e.EntryId))
            .Include(e => e.Labels)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CashEntry>> GetRecentUnlabelled(int count, CancellationToken cancellationToken = default)
    {
        if (count <= 0) return [];

        return await context.CurrencyEntries
            .AsNoTracking()
            .Where(e => !e.Labels.Any())
            .Where(e => e.Description != null && e.Description != "")
            .OrderByDescending(e => e.PostingDate)
            .ThenByDescending(e => e.EntryId)
            .Take(count)
            .ToListAsync(cancellationToken);
    }
}