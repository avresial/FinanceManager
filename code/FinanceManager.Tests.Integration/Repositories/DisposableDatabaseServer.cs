using Microsoft.Data.SqlClient;
using Npgsql;
using System.ComponentModel;
using System.Diagnostics;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Starts a PostgreSQL or SQL Server container for one test and returns its connection string.</summary>
internal static class DisposableDatabaseServer
{
    // Put every class that starts a database container in this collection. Concurrent servers can exhaust
    // Docker's memory, but each test still owns its container and can run concurrent transactions.
    // This applies within one test process; CI shards run on separate machines.
    public const string CollectionName = "Disposable database servers";

    private const string _sqlServerPassword = "Fm-Rules-Migration-1!";

    public static Task Remove(string containerName) => DockerExitCode(CancellationToken.None, "rm", "--force", containerName);

    public static async Task<string> StartPostgres(string containerName, CancellationToken cancellationToken)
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

    public static async Task<string> StartSqlServer(string containerName, CancellationToken cancellationToken)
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
                return new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "FmMigration" }.ConnectionString;
            }
            catch (SqlException) when (attempt < 239)
            {
                await Task.Delay(500, cancellationToken);
            }
        }

        throw new InvalidOperationException("SQL Server container did not become ready.");
    }

    public static async Task<bool> DockerAvailable(CancellationToken cancellationToken)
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