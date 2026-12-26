using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace FinanceManager.Infrastructure.Features.Assets.Repositories;

internal static class AssetCatalogStep
{
    /// <summary>Runs reads and writes that depend on each other in one transaction.</summary>
    /// <exception cref="AssetChangeRefusedException">The change collided with another one.</exception>
    public static async Task<T> InOneStepAsync<T>(this AppDbContext context, Func<Task<T>> change,
        CancellationToken cancellationToken, IsolationLevel isolation = IsolationLevel.Serializable)
    {
        if (!context.Database.IsRelational()) return await change();

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(isolation, cancellationToken);
            var result = await change();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        // Outside the transaction, so it is rolled back by now.
        catch (Exception exception)
        {
            // A later save on this context would otherwise write what was rolled back, without the checks of this step.
            context.ChangeTracker.Clear();
            // A key taken since the caller checked it is a collision too.
            if (exception.IsWriteConflict() || exception.IsDuplicateKey())
                throw new AssetChangeRefusedException(exception);
            throw;
        }
    }
}