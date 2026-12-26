using FinanceManager.Infrastructure;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using System.ComponentModel;
using System.Diagnostics;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class PostgresConnectionTimeoutTests
{
    [Fact]
    public async Task PausedPostgres_ThrowsConnectionOpenTimeoutThroughEfCore()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DockerAvailable(cancellationToken), "Docker is required for the PostgreSQL timeout test.");
        var containerName = $"fm-timeout-test-{Guid.NewGuid():N}";

        try
        {
            var connectionString = await StartPostgres(containerName, cancellationToken);
            var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
            await using var context = new AppDbContext(options);

            Assert.Equal(1, await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken));
            NpgsqlConnection.ClearPool(Assert.IsType<NpgsqlConnection>(context.Database.GetDbConnection()));
            await Docker(cancellationToken, "pause", containerName);

            var repository = new CurrencyRepository(context);
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repository.GetCurrencies(cancellationToken).ToListAsync(cancellationToken).AsTask());

            var providerFailure = Assert.IsType<NpgsqlException>(failure.InnerException);
            Assert.IsType<TimeoutException>(providerFailure.InnerException);
            // Npgsql retries the open without GSS/SSL after the first attempt times out, so the frame that
            // finally throws (deadline check, socket connect, or startup read) depends on how much of the
            // timeout is left. Assert the open path itself rather than that varying leaf frame.
            var providerStack = providerFailure.StackTrace;
            Assert.NotNull(providerStack);
            Assert.Contains("NpgsqlConnector.Open(", providerStack);
            Assert.Contains("PoolingDataSource.OpenNewConnector", providerStack);
            Assert.Contains("RelationalConnection.OpenAsync", providerStack);
            Assert.Contains("CurrencyRepository.EnsureDefaults", failure.ToString());
        }
        finally
        {
            await DockerExitCode(CancellationToken.None, "unpause", containerName);
            await DockerExitCode(CancellationToken.None, "rm", "--force", containerName);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3000)]
    public async Task RegisteredContext_RecoversWhenPostgresResumesAfterConnectionTimeout(int resumeDelayMilliseconds)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DockerAvailable(cancellationToken), "Docker is required for the PostgreSQL recovery test.");
        var containerName = $"fm-timeout-test-{Guid.NewGuid():N}";

        try
        {
            var connectionString = await StartPostgres(containerName, cancellationToken);
            using var recoveryTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var retryLogger = new RetrySignalLogger(() =>
            {
                // ILogger.Log is synchronous: finish resuming before the interceptor starts its retry.
                // The delayed case exceeds the connection timeout to model a loaded runner's handoff.
                Task.Delay(resumeDelayMilliseconds, recoveryTimeout.Token).GetAwaiter().GetResult();
                Docker(recoveryTimeout.Token, "unpause", containerName).GetAwaiter().GetResult();
            });
            await using var provider = CreateProvider(connectionString, retryLogger);
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            Assert.Equal(1, await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken));
            NpgsqlConnection.ClearPool(Assert.IsType<NpgsqlConnection>(context.Database.GetDbConnection()));
            await Docker(cancellationToken, "pause", containerName);

            recoveryTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            Assert.Equal(1, await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(recoveryTimeout.Token));
            Assert.Equal(1, retryLogger.WarningCount);

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            Assert.Equal(1, await context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken));
            await transaction.RollbackAsync(cancellationToken);
        }
        finally
        {
            await DockerExitCode(CancellationToken.None, "unpause", containerName);
            await DockerExitCode(CancellationToken.None, "rm", "--force", containerName);
        }
    }

    [Fact]
    public async Task RegisteredContext_DoesNotRetryExhaustedConnectionPool()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DockerAvailable(cancellationToken), "Docker is required for the PostgreSQL pool test.");
        var containerName = $"fm-timeout-test-{Guid.NewGuid():N}";

        try
        {
            // Readiness must warm this exact pool, not a different pool followed by a cold one-second open.
            var connectionString = await StartPostgres(containerName, cancellationToken, timeoutSeconds: 1, maxPoolSize: 1);
            var retryLogger = new RetrySignalLogger();
            await using var provider = CreateProvider(connectionString, retryLogger);
            await using var heldConnection = new NpgsqlConnection(connectionString);
            await heldConnection.OpenAsync(cancellationToken);
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => context.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken));

            var providerFailure = Assert.IsType<NpgsqlException>(failure.InnerException);
            Assert.IsType<TimeoutException>(providerFailure.InnerException);
            Assert.StartsWith("The connection pool has been exhausted", providerFailure.Message);
            Assert.Equal(0, retryLogger.WarningCount);
        }
        finally
        {
            await DockerExitCode(CancellationToken.None, "rm", "--force", containerName);
        }
    }

    private static ServiceProvider CreateProvider(string connectionString, RetrySignalLogger? retryLogger = null)
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["DatabaseProvider"] = "PostgreSQL"
        });
        var services = new ServiceCollection();
        services.AddLogging();
        if (retryLogger is not null)
            services.AddSingleton<ILogger<PostgresConnectionOpenRetryInterceptor>>(retryLogger);
        services.AddDatabase(configuration);
        return services.BuildServiceProvider();
    }

    private sealed class RetrySignalLogger(Action? beforeRetry = null) : ILogger<PostgresConnectionOpenRetryInterceptor>
    {
        private int _warningCount;

        public int WarningCount => Volatile.Read(ref _warningCount);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullLogger.Instance.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel != LogLevel.Warning)
                return;

            Interlocked.Increment(ref _warningCount);
            beforeRetry?.Invoke();
        }
    }

    private static async Task<string> StartPostgres(
        string containerName, CancellationToken cancellationToken, int timeoutSeconds = 2, int maxPoolSize = 100)
    {
        await Docker(cancellationToken, "run", "--detach", "--rm", "--name", containerName,
            "--env", "POSTGRES_HOST_AUTH_METHOD=trust", "--publish", "127.0.0.1::5432", "postgres:17");

        var portOutput = await Docker(cancellationToken, "port", containerName, "5432/tcp");
        var port = int.Parse(portOutput.Trim().Split(':').Last());
        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = port,
            Database = "postgres",
            Username = "postgres",
            Timeout = timeoutSeconds,
            CommandTimeout = 2,
            Pooling = true,
            MaxPoolSize = maxPoolSize
        }.ConnectionString;

        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync(cancellationToken);
                return connectionString;
            }
            catch (NpgsqlException) when (attempt < 39)
            {
                await Task.Delay(250, cancellationToken);
            }

        }

        throw new InvalidOperationException("PostgreSQL container did not become ready.");
    }

    private static async Task<bool> DockerAvailable(CancellationToken cancellationToken)
    {
        try
        {
            return await DockerExitCode(cancellationToken, "info", "--format", "{{.ServerVersion}}") == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    // RunAndCaptureTextAsync drains stdout and stderr together, so a chatty stderr cannot fill its pipe and
    // stall the process while stdout is still being read.
    private static async Task<string> Docker(CancellationToken cancellationToken, params string[] arguments)
    {
        var result = await Process.RunAndCaptureTextAsync("docker", arguments, cancellationToken);
        ThrowIfCanceled(result.ExitStatus, cancellationToken);
        if (result.ExitStatus.ExitCode != 0)
            throw new InvalidOperationException($"docker {arguments[0]} failed: {result.StandardError}");

        return result.StandardOutput;
    }

    private static async Task<int> DockerExitCode(CancellationToken cancellationToken, params string[] arguments)
    {
        var status = await Process.RunAsync("docker", arguments, silent: true, cancellationToken);
        ThrowIfCanceled(status, cancellationToken);
        return status.ExitCode;
    }

    // The .NET 11 run helpers kill the process on cancellation and can report it through Canceled instead of
    // throwing. Surface it as cancellation so a canceled run is never read as a Docker failure or absence.
    private static void ThrowIfCanceled(ProcessExitStatus status, CancellationToken cancellationToken)
    {
        if (status.Canceled)
            throw new OperationCanceledException(cancellationToken);
    }

}