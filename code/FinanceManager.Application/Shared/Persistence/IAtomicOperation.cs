namespace FinanceManager.Application.Shared.Persistence;

/// <summary>
/// Runs several writes as one: all of them are stored or none, on a relational database.
/// Save your own staged changes first or inside the operation: when it fails, every change that is still tracked is discarded, also
/// changes staged before the call, so nothing staged earlier may be expected in a later save.
/// </summary>
public interface IAtomicOperation
{
    /// <summary>
    /// An exception after <paramref name="operation"/> has returned comes from the commit, so the writes may be stored.
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="ExecuteAsync{T}"/>, for an operation that writes rows back from what it read: the operation fails instead of
    /// overwriting a change that another request made to a read row in the meantime.
    /// </summary>
    Task<T> ExecuteRepeatableReadAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="ExecuteAsync{T}"/>, for an operation that decides from what it read what to delete and insert: what it read cannot
    /// change under it, and two such operations never both act on the same rows. When the database reports an overlapping change,
    /// everything is rolled back and <paramref name="operation"/> runs again on the current rows, so it must keep no state between runs.
    /// </summary>
    Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);
}