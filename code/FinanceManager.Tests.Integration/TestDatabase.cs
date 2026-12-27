using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Collections.Concurrent;
using Xunit;

namespace FinanceManager.Tests.Integration;

internal sealed class TestDatabase : IDisposable
{
    // One root for the whole run: EF keeps a separate model and query cache for every root, so a root per test made each
    // test build the model and compile its queries again. The database name, unique per test or shared host, isolates the data.
    private static readonly InMemoryDatabaseRoot _databaseRoot = new();
    private static readonly ConcurrentDictionary<string, AppDbContext> _sharedContexts = [];
    private static readonly AsyncLocal<string?> _scopedDatabaseName = new();
    private readonly string _databaseName;
    private readonly bool _shared;

    public AppDbContext Context { get; }

    public TestDatabase()
    {
        _databaseName = _scopedDatabaseName.Value
            ?? Guid.NewGuid().ToString();
        _shared = _scopedDatabaseName.Value is not null;
        Context = _shared
            ? _sharedContexts.GetOrAdd(_databaseName, CreateContext)
            : CreateContext(_databaseName);
    }

    internal static IDisposable UseDatabase(string databaseName) => new DatabaseScope(databaseName);

    public void Dispose()
    {
        if (_shared)
        {
            Context.ChangeTracker.Clear();
            return;
        }

        Context.Database.EnsureDeleted();
        Context.Dispose();
        GC.SuppressFinalize(this);
    }

    private static AppDbContext CreateContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(databaseName, _databaseRoot)
            // The production registration maps the MCP grants, which a password change revokes.
            .UseOpenIddict();
        return new AppDbContext(options.Options);
    }

    private sealed class DatabaseScope : IDisposable
    {
        private readonly string? _previousName = _scopedDatabaseName.Value;

        public DatabaseScope(string databaseName) => _scopedDatabaseName.Value = databaseName;

        public void Dispose() => _scopedDatabaseName.Value = _previousName;
    }
}