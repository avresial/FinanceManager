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
}