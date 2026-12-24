namespace FinanceManager.Infrastructure.Persistence;

/// <summary>
/// Runs work against the main database regardless of who is asking, for data shared by all users.
/// </summary>
internal static class MainDatabase
{
    /// <summary>
    /// <see cref="AppDbContext"/> picks its database from the current request, which is visible through the
    /// execution context. The work runs without it, so a scope created inside <paramref name="work"/> resolves
    /// the main database.
    /// </summary>
    public static Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }
}