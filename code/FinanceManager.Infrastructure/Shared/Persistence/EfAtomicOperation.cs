using FinanceManager.Application.Shared.Persistence;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Data;

namespace FinanceManager.Infrastructure.Shared.Persistence;

public sealed class EfAtomicOperation(AppDbContext context) : IAtomicOperation
{
    private const int _serializableAttempts = 3;

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        Execute(operation, IsolationLevel.Unspecified, cancellationToken);

    public Task<T> ExecuteRepeatableReadAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        Execute(operation, IsolationLevel.RepeatableRead, cancellationToken);

    public async Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await Execute(operation, IsolationLevel.Serializable, cancellationToken);
            }
            catch (Exception exception) when (attempt < _serializableAttempts && IsOverlappingChange(exception))
            {
                // The database has rolled everything back; the next attempt reads what the other change left.
            }
        }
    }

    private async Task<T> Execute<T>(Func<CancellationToken, Task<T>> operation, IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
            return await operation(cancellationToken);

        await using var session = await KeepLevelInside(isolationLevel, cancellationToken);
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
            // Disposing rolls back. An explicit rollback throws when the database has already ended the transaction, as it does for an
            // overlapping change, and would hide the reason.
            throw;
        }
    }

    // SQL Server keeps a transaction's level on the connection after the transaction, also in the pool. Without the reset, a later
    // unrelated request would take the same locks.
    private async Task<IAsyncDisposable?> KeepLevelInside(IsolationLevel isolationLevel, CancellationToken cancellationToken)
    {
        if (isolationLevel == IsolationLevel.Unspecified || !context.Database.IsSqlServer())
            return null;

        await context.Database.OpenConnectionAsync(cancellationToken);
        return new LevelReset(context);
    }

    private sealed class LevelReset(AppDbContext context) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (context.Database.GetDbConnection().State == ConnectionState.Open)
                    await context.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ COMMITTED", CancellationToken.None);
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }
    }

    // PostgreSQL answers with a serialization failure or a deadlock, SQL Server with a deadlock. Both mean that nothing was stored.
    private static bool IsOverlappingChange(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
            if (exception is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected } or SqlException { Number: 1205 })
                return true;
        return false;
    }
}