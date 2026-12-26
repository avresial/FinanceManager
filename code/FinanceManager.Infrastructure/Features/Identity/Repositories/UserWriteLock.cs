using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Identity.Repositories;

internal static class UserWriteLock
{
    private static readonly SemaphoreSlim _inMemoryGate = new(1);

    // PostgreSQL and SQL Server both retain the write lock until commit. Use the existing user row so
    // issuing a link, redeeming it, and rotating an existing session agree on the order of writes.
    public static async Task<bool> Execute(
        AppDbContext context, int userId, Func<Task<bool>> write, CancellationToken cancellationToken = default)
    {
        if (context.Database.IsRelational())
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var locked = await context.Users.Where(x => x.Id == userId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.FailedLoginAttempts, x => x.FailedLoginAttempts), cancellationToken);
            if (locked == 0 || !await write()) return false;
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        await _inMemoryGate.WaitAsync(cancellationToken);
        try
        {
            return await write();
        }
        finally
        {
            _inMemoryGate.Release();
        }
    }
}