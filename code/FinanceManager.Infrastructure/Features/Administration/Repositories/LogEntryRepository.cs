using FinanceManager.Domain.Administration.Logging;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Administration.Repositories;

public class LogEntryRepository(AppDbContext context) : ILogEntryRepository
{
    public async Task AddRange(IEnumerable<LogEntry> entries, CancellationToken cancellationToken = default)
    {
        context.LogEntries.AddRange(entries);
        await context.SaveChangesAsync(cancellationToken);
    }

    public Task<List<LogEntry>> GetLatest(int count, IReadOnlyCollection<LogSeverity>? levels = null, CancellationToken cancellationToken = default)
    {
        var query = context.LogEntries.AsNoTracking();
        if (levels is { Count: > 0 })
            query = query.Where(e => levels.Contains(e.Level));

        return query
            .OrderByDescending(e => e.TimestampUtc)
            .ThenByDescending(e => e.Id)
            .Take(count)
            .ToListAsync(cancellationToken);
    }

    public async Task<(List<LogEntry> Items, int TotalCount)> GetPaged(
        int skip,
        int take,
        IReadOnlyCollection<LogSeverity>? levels = null,
        CancellationToken cancellationToken = default) =>
        await GetPaged(skip, take, levels, fromUtc: null, toUtc: null, search: null, cancellationToken);

    public async Task<(List<LogEntry> Items, int TotalCount)> GetPaged(
        int skip,
        int take,
        IReadOnlyCollection<LogSeverity>? levels,
        DateTime? fromUtc,
        DateTime? toUtc,
        string? search,
        CancellationToken cancellationToken = default)
    {
        var query = context.LogEntries.AsNoTracking();
        if (levels is { Count: > 0 })
            query = query.Where(e => levels.Contains(e.Level));
        if (fromUtc is DateTime from)
            query = query.Where(e => e.TimestampUtc >= from);
        if (toUtc is DateTime to)
            query = query.Where(e => e.TimestampUtc <= to);
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? null : search.Trim().ToLower();
        if (normalizedSearch is not null)
        {
            query = query.Where(e =>
                e.Message.ToLower().Contains(normalizedSearch) ||
                e.Category.ToLower().Contains(normalizedSearch) ||
                (e.Exception != null && e.Exception.ToLower().Contains(normalizedSearch)) ||
                (e.EventName != null && e.EventName.ToLower().Contains(normalizedSearch)));
        }

        var page = query
            .OrderByDescending(e => e.TimestampUtc)
            .ThenByDescending(e => e.Id)
            .Skip(skip)
            .Take(take);

        if (skip == 0 && take > 0 && normalizedSearch is not null)
        {
            var firstPage = await page.ToListAsync(cancellationToken);

            // A short first page already contains every match.
            if (firstPage.Count < take)
                return (firstPage, firstPage.Count);

            return (firstPage, await query.CountAsync(cancellationToken));
        }

        var total = await query.CountAsync(cancellationToken);
        return (await page.ToListAsync(cancellationToken), total);
    }

    public Task<int> DeleteOlderThan(DateTime cutoffUtc, CancellationToken cancellationToken = default) =>
        context.LogEntries
            .Where(e => e.TimestampUtc < cutoffUtc)
            .ExecuteDeleteAsync(cancellationToken);
}