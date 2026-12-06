using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Components.Shared.Services;

/// <summary>
/// In-memory <see cref="ISnapshotService"/> that keeps each snapshot as JSON, the way local storage does, so a read
/// returns a fresh copy and a shape that cannot round-trip fails the test.
/// </summary>
internal sealed class JsonSnapshotService : ISnapshotService
{
    private readonly Dictionary<string, string> _entries = [];
    private readonly Dictionary<string, int> _writesByKey = [];

    public IReadOnlyCollection<string> Keys => _entries.Keys;

    public int WriteCount { get; private set; }

    public int WritesFor(string key) => _writesByKey.GetValueOrDefault(key);

    public Task<T?> GetAsync<T>(string key) where T : SnapshotBase =>
        Task.FromResult(_entries.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<T>(json) : null);

    public Task SetAsync<T>(string key, T snapshot) where T : SnapshotBase
    {
        snapshot.SchemaVersion = SnapshotBase.CurrentSchemaVersion;
        _entries[key] = JsonSerializer.Serialize(snapshot);
        _writesByKey[key] = _writesByKey.GetValueOrDefault(key) + 1;
        WriteCount++;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        _entries.Remove(key);
        return Task.CompletedTask;
    }
}