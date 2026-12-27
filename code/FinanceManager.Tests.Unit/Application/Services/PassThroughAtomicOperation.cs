using FinanceManager.Application.Shared.Persistence;

namespace FinanceManager.Tests.Unit.Application.Services;

// Runs the operation directly, like EfAtomicOperation on a non-relational provider, counts the atomic scopes opened
// and reports when one commits, so tests can check what happens after the commit.
internal sealed class PassThroughAtomicOperation : IAtomicOperation
{
    public int Calls { get; private set; }

    public bool IsExecuting { get; private set; }

    public Action? Committed { get; set; }

    public Task<T> ExecuteRepeatableReadAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        ExecuteAsync(operation, cancellationToken);

    public Task<T> ExecuteSerializableAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default) =>
        ExecuteAsync(operation, cancellationToken);

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        Calls++;
        T result;
        IsExecuting = true;
        try
        {
            result = await operation(cancellationToken);
        }
        finally
        {
            IsExecuting = false;
        }
        Committed?.Invoke();
        return result;
    }
}