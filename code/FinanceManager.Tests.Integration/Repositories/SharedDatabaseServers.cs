using Microsoft.Data.SqlClient;
using Npgsql;
using System.ComponentModel;
using System.Diagnostics;
using Xunit;

[assembly: AssemblyFixture(typeof(FinanceManager.Tests.Integration.Repositories.SharedDatabaseServers))]

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// One PostgreSQL and one SQL Server container for the whole run. Each test gets the name of a database of its own that does not
/// exist yet, so tests stay isolated without starting a server each.
/// </summary>
public sealed class SharedDatabaseServers : IAsyncDisposable
{
    private const string _sqlServerPassword = "Fm-Rules-Migration-1!";

    // Many tests connect at once when the run starts, and on a busy machine Docker can take over half a minute to answer.
    private const int _connectSeconds = 120;

    private static readonly string _postgresContainer = $"fm-tests-postgres-{Guid.NewGuid():N}";
    private static readonly string _sqlServerContainer = $"fm-tests-sqlserver-{Guid.NewGuid():N}";

    // Started by the first test that needs them and shared, so they must not end with that test's cancellation token.
    private static readonly Lazy<Task<bool>> _dockerAvailable = new(() => ProbeDocker(CancellationToken.None));
    private static readonly CancellationTokenSource _startupDeadline = new();
    private static readonly Lazy<Task<string>> _postgres = new(() => StartPostgres(_postgresContainer, _startupDeadline.Token));
    private static readonly Lazy<Task<string>> _sqlServer = new(() => StartSqlServer(_sqlServerContainer, _startupDeadline.Token));

    public static Task<bool> DockerAvailable(CancellationToken cancellationToken) => _dockerAvailable.Value.WaitAsync(cancellationToken);

    /// <summary>Connection string of a new PostgreSQL database. The caller creates it with EnsureCreated or Migrate.</summary>
    public static async Task<string> NewPostgresDatabase(CancellationToken cancellationToken) =>
        new NpgsqlConnectionStringBuilder(await _postgres.Value.WaitAsync(cancellationToken)) { Database = NewName(), Timeout = _connectSeconds }.ConnectionString;

    /// <summary>Connection string of a new SQL Server database. The caller creates it with EnsureCreated or Migrate.</summary>
    public static async Task<string> NewSqlServerDatabase(CancellationToken cancellationToken) =>
        new SqlConnectionStringBuilder(await _sqlServer.Value.WaitAsync(cancellationToken)) { InitialCatalog = NewName(), ConnectTimeout = _connectSeconds }.ConnectionString;

    public async ValueTask DisposeAsync()
    {
        // Allow for SQL Server startup under emulation, but cancel a stuck docker run during teardown.
        using var deadline = _startupDeadline;
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        await CleanupAsync([(_postgres, _postgresContainer), (_sqlServer, _sqlServerContainer)], RemoveContainer, deadline.Token);
    }

    private static async Task RemoveContainer(string name)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Docker(timeout.Token, "rm", "--force", name);
    }

    internal static async ValueTask CleanupAsync(
        (Lazy<Task<string>> Startup, string Container)[] servers, Func<string, Task> remove, CancellationToken deadline)
    {
        var errors = new List<Exception>();
        foreach (var (startup, container) in servers)
        {
            if (!startup.IsValueCreated) continue;

            try
            {
                await startup.Value.WaitAsync(deadline);
            }
            catch (Exception ex)
            {
                // Startup can fail after Docker creates the container.
                errors.Add(new InvalidOperationException($"Startup failed for {container}.", ex));
            }

            try
            {
                await remove(container);
            }
            catch (Exception ex)
            {
                errors.Add(new InvalidOperationException($"Removal failed for {container}.", ex));
            }
        }

        if (errors.Count > 0) throw new AggregateException(errors);
    }

    private static string NewName() => $"fm_{Guid.NewGuid():N}";

    private static async Task<string> StartPostgres(string containerName, CancellationToken cancellationToken)
    {
        await Docker(cancellationToken, "run", "--detach", "--rm", "--name", containerName,
            "--env", "POSTGRES_HOST_AUTH_METHOD=trust", "--publish", "127.0.0.1::5432", "postgres:17");

        var portOutput = await Docker(cancellationToken, "port", containerName, "5432/tcp");
        var connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = int.Parse(portOutput.Trim().Split(':').Last()),
            Database = "postgres",
            Username = "postgres",
            Timeout = 5,
            CommandTimeout = 60
        }.ConnectionString;

        for (var attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                return connectionString;
            }
            catch (NpgsqlException) when (attempt < 59)
            {
                await Task.Delay(250, cancellationToken);
            }
        }

        throw new InvalidOperationException("PostgreSQL container did not become ready.");
    }

    private static async Task<string> StartSqlServer(string containerName, CancellationToken cancellationToken)
    {
        await Docker(cancellationToken, "run", "--detach", "--rm", "--name", containerName,
            "--env", "ACCEPT_EULA=Y", "--env", $"MSSQL_SA_PASSWORD={_sqlServerPassword}", "--publish", "127.0.0.1::1433",
            "mcr.microsoft.com/mssql/server:2022-latest");

        var portOutput = await Docker(cancellationToken, "port", containerName, "1433/tcp");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = $"127.0.0.1,{portOutput.Trim().Split(':').Last()}",
            InitialCatalog = "master",
            UserID = "sa",
            Password = _sqlServerPassword,
            TrustServerCertificate = true,
            ConnectTimeout = 5,
            CommandTimeout = 120
        }.ConnectionString;

        // SQL Server needs noticeably longer than PostgreSQL to accept logins, especially under emulation.
        for (var attempt = 0; attempt < 240; attempt++)
        {
            try
            {
                await using var connection = new SqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                return connectionString;
            }
            catch (SqlException) when (attempt < 239)
            {
                await Task.Delay(500, cancellationToken);
            }
        }

        throw new InvalidOperationException("SQL Server container did not become ready.");
    }

    private static async Task<bool> ProbeDocker(CancellationToken cancellationToken)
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

    private static async Task<string> Docker(CancellationToken cancellationToken, params string[] arguments)
    {
        var result = await Process.RunAndCaptureTextAsync("docker", arguments, cancellationToken);
        if (result.ExitStatus.Canceled) throw new OperationCanceledException(cancellationToken);
        if (result.ExitStatus.ExitCode != 0)
            throw new InvalidOperationException($"docker {arguments[0]} failed: {result.StandardError}");

        return result.StandardOutput;
    }

    private static async Task<int> DockerExitCode(CancellationToken cancellationToken, params string[] arguments)
    {
        var status = await Process.RunAsync("docker", arguments, silent: true, cancellationToken);
        if (status.Canceled) throw new OperationCanceledException(cancellationToken);
        return status.ExitCode;
    }
}