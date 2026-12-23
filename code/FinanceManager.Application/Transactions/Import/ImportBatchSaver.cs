using FinanceManager.Domain.Transactions.Shared.Repositories;

namespace FinanceManager.Application.Transactions.Import;

/// <summary>Saves imported rows together and, when the database refuses a batch, narrows the failure down to the rows that cause it.</summary>
internal static class ImportBatchSaver
{
    // Bounds one save, and so the change tracker, the provider's command batch and what a cancelled save loses.
    public const int BatchSize = 500;

    /// <param name="batch">The rows to save, in the order they should be stored.</param>
    /// <param name="save">Saves the given rows, all or none.</param>
    /// <param name="onFinished">Called once for every part of the batch, in order: with <c>null</c> when it was saved, otherwise with the reason.</param>
    /// <param name="cancellationToken">Checked before every save.</param>
    public static Task SaveAsync<T>(
        IReadOnlyList<T> batch,
        Func<IReadOnlyList<T>, Task> save,
        Func<IReadOnlyList<T>, Exception?, Task> onFinished,
        CancellationToken cancellationToken) =>
        SaveAsync(batch, save, onFinished, retriedTemporaryFailure: false, cancellationToken);

    private static async Task SaveAsync<T>(
        IReadOnlyList<T> batch,
        Func<IReadOnlyList<T>, Task> save,
        Func<IReadOnlyList<T>, Exception?, Task> onFinished,
        bool retriedTemporaryFailure,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Exception? failure = null;
        try
        {
            await save(batch);
        }
        catch (Exception ex)
        {
            // Some providers report a cancelled command as an ordinary database error.
            cancellationToken.ThrowIfCancellationRequested();
            failure = ex;
        }

        // Only a refused batch is saved again: after any other failure its rows may already be stored and would be duplicated.
        // Smaller parts do not help an unreachable database, so a temporary failure gets one more round instead of one per row.
        if (failure is TransactionBatchRejectedException rejected && batch.Count > 1 && !(rejected.IsTemporary && retriedTemporaryFailure))
        {
            var half = batch.Count / 2;
            var retried = retriedTemporaryFailure || rejected.IsTemporary;
            await SaveAsync([.. batch.Take(half)], save, onFinished, retried, cancellationToken);
            await SaveAsync([.. batch.Skip(half)], save, onFinished, retried, cancellationToken);
            return;
        }

        await onFinished(batch, failure);
    }
}