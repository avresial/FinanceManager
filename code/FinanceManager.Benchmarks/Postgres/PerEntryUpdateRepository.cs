using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// The "before" side of the comparison: saves a page of entries the way the rules did before the batched update, with one
/// production <c>UpdateByOwner</c> call, and so one cache invalidation, per entry. Everything else is the production code.
/// </summary>
internal sealed class PerEntryUpdateRepository(AppDbContext context, ICacheInvalidator cacheInvalidator)
    : CachedTransactionEntryRepository<CashEntry>(new CashEntryRepository(context), cacheInvalidator), ITransactionEntryRepository<CashEntry>
{
    async Task<int> ITransactionEntryRepository<CashEntry>.UpdateByOwner(int userId, IReadOnlyCollection<CashEntry> entries, CancellationToken cancellationToken)
    {
        var updated = 0;
        foreach (var entry in entries)
            if (await UpdateByOwner(userId, entry, cancellationToken))
                updated++;
        return updated;
    }
}