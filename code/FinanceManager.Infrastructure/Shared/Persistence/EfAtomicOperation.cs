using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace FinanceManager.Infrastructure.Shared.Persistence;

public sealed class EfAtomicOperation(AppDbContext context) : IAtomicOperation
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        Execute(operation, IsolationLevel.Unspecified, cancellationToken);

    public Task<T> ExecuteRepeatableReadAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        Execute(operation, IsolationLevel.RepeatableRead, cancellationToken);

    private async Task<T> Execute<T>(Func<CancellationToken, Task<T>> operation, IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
            return await operation(cancellationToken);

        await using var transaction = await context.Database.BeginTransactionAsync(isolationLevel, cancellationToken);
        try
        {
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            // Whatever is still tracked describes the rolled-back rows, and the next save would write it again.
            context.ChangeTracker.Clear();
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}