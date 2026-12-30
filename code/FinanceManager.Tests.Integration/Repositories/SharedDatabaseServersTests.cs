using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

public sealed class SharedDatabaseServersTests
{
    [Fact]
    public async Task CancelledCaller_DoesNotRemoveContainerBeforeStartupCompletes()
    {
        var startup = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new Lazy<Task<string>>(() => startup.Task);
        var unused = new Lazy<Task<string>>(() => throw new InvalidOperationException());
        using var caller = new CancellationTokenSource();
        var wait = server.Value.WaitAsync(caller.Token);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

        var removed = new List<string>();
        var cleanup = SharedDatabaseServers.CleanupAsync([(server, "used"), (unused, "unused")],
            name => { removed.Add(name); return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.Empty(removed);
        startup.SetResult("ready");
        await cleanup;
        Assert.Equal(["used"], removed);
        Assert.False(unused.IsValueCreated);
    }

    [Fact]
    public async Task StartupAndRemovalErrors_AreReportedAfterBothCleanupAttempts()
    {
        var failed = new Lazy<Task<string>>(() => Task.FromException<string>(new InvalidOperationException("startup")));
        var ready = new Lazy<Task<string>>(() => Task.FromResult("ready"));
        _ = failed.Value;
        _ = ready.Value;
        var removed = new List<string>();

        Task Remove(string name)
        {
            removed.Add(name);
            if (name == "first") throw new InvalidOperationException("removal");
            return Task.CompletedTask;
        }

        var error = await Assert.ThrowsAsync<AggregateException>(() => SharedDatabaseServers.CleanupAsync(
            [(failed, "first"), (ready, "second")], Remove, TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(["first", "second"], removed);
        Assert.Equal(["startup", "removal"], error.InnerExceptions.Select(e => e.InnerException?.Message));
    }

    [Fact]
    public async Task ExpiredDeadline_StillAttemptsRemoval()
    {
        var server = new Lazy<Task<string>>(() => new TaskCompletionSource<string>().Task);
        _ = server.Value;
        var removed = false;

        var error = await Assert.ThrowsAsync<AggregateException>(() => SharedDatabaseServers.CleanupAsync(
            [(server, "stuck")], _ => { removed = true; return Task.CompletedTask; }, new CancellationToken(true)).AsTask());

        Assert.True(removed);
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(error.InnerExceptions).InnerException);
    }
}