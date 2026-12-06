using FinanceManager.Application.Shared.Persistence;

namespace FinanceManager.Tests.Unit.Application.Services;

// Runs the operation directly, like EfAtomicOperation on a non-relational provider, and counts the atomic scopes opened.
internal sealed class PassThroughAtomicOperation : IAtomicOperation
{
    public int Calls { get; private set; }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        Calls++;
        return operation(cancellationToken);
    }
}