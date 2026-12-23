using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>
/// The "before" side of the cash import: saves the rows of each day on their own, as the import did before it collected them
/// into batches. Everything else is the production code.
/// </summary>
internal sealed class PerDaySaveRepository(AppDbContext context, ICacheInvalidator cacheInvalidator)
    : CachedTransactionEntryRepository<CashEntry>(new CashEntryRepository(context), cacheInvalidator), ITransactionEntryRepository<CashEntry>
{
    async Task<bool> ITransactionEntryRepository<CashEntry>.Add(IEnumerable<CashEntry> entries, CancellationToken cancellationToken)
    {
        foreach (var day in entries.GroupBy(entry => entry.PostingDate.Date))
            if (!await Add(day, cancellationToken))
                return false;
        return true;
    }
}