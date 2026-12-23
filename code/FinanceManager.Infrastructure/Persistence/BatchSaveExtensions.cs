using FinanceManager.Domain.Transactions.Shared.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data.Common;

namespace FinanceManager.Infrastructure.Persistence;

internal static class BatchSaveExtensions
{
    /// <summary>
    /// Saves the staged new transactions together: either all of them or none. Nothing stays tracked afterwards, so a later save
    /// neither repeats a failed one nor slows down with every batch.
    /// </summary>
    /// <exception cref="TransactionBatchRejectedException">The database refused the batch and saved nothing.</exception>
    public static async Task SaveBatchAsync(this AppDbContext context, CancellationToken cancellationToken)
    {
        var transactionBehavior = context.Database.AutoTransactionBehavior;
        // With an explicit transaction a DbUpdateException always comes before the commit, so it proves that nothing was saved.
        context.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        // The in-memory provider has no transaction and may have kept a part of the batch.
        catch (DbUpdateException exception) when (context.Database.IsRelational())
        {
            throw new TransactionBatchRejectedException(exception.Message, IsTemporary(exception), exception);
        }
        finally
        {
            context.Database.AutoTransactionBehavior = transactionBehavior;
            context.ChangeTracker.Clear();
        }
    }

    // SqlClient does not mark its own command timeout (-2) as transient.
    private static bool IsTemporary(DbUpdateException exception) =>
        exception.InnerException is DbException { IsTransient: true } or SqlException { Number: -2 };
}