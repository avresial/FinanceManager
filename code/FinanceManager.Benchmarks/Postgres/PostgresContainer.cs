using Npgsql;
using System.Diagnostics;

namespace FinanceManager.Benchmarks.Postgres;

/// <summary>A throwaway PostgreSQL 17 container with its default, durable settings. Needs the docker CLI.</summary>
internal sealed class PostgresContainer : IAsyncDisposable
{
    private const string _image = "postgres:17";
    private readonly string _name;

    private PostgresContainer(string name) => _name = name;

    public string ConnectionString { get; private set; } = string.Empty;

    public static async Task<PostgresContainer> Start()
    {
        var container = new PostgresContainer($"fm-bench-{Guid.NewGuid():N}");
        var password = Guid.NewGuid().ToString("N");
        try
        {
            await Docker("run", "--detach", "--rm", "--name", container._name,
                "--env", $"POSTGRES_PASSWORD={password}", "--publish", "127.0.0.1::5432", _image);
            var port = int.Parse((await Docker("port", container._name, "5432/tcp")).Trim().Split(':').Last());
            container.ConnectionString = new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1",
                Port = port,
                Database = "postgres",
                Username = "postgres",
                Password = password,
                CommandTimeout = 600
            }.ConnectionString;
            await container.WaitUntilReady();
            return container;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        try
        {
            await Docker("rm", "--force", _name);
        }
        catch (InvalidOperationException exception)
        {
            // Not rethrown, because that would hide the error that ended the run.
            Console.Error.WriteLine($"The container {_name} may still be running: {exception.Message}");
        }
    }

    public async Task Execute(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<string> Scalar(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
    }

    private async Task WaitUntilReady()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await Scalar("SELECT 1");
                return;
            }
            catch (NpgsqlException) when (attempt < 120)
            {
                await Task.Delay(250);
            }
        }
    }

    private static async Task<string> Docker(params string[] arguments)
    {
        var result = await Process.RunAndCaptureTextAsync("docker", arguments);
        return result.ExitStatus.ExitCode == 0
            ? result.StandardOutput
            : throw new InvalidOperationException($"docker {arguments[0]} failed: {result.StandardError}");
    }
}