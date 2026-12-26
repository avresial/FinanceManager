using System.Text.RegularExpressions;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Fails when a test file starts a database container without joining the collection that runs such classes one at a time in a test process.</summary>
[Trait("Category", "Integration")]
public sealed partial class DisposableDatabaseCollectionTests
{
    [Fact]
    public void EveryClassThatStartsADatabaseContainer_IsInTheDisposableDatabaseCollection()
    {
        var sources = Directory.EnumerateFiles(ProjectDirectory(), "*Tests.cs", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), File.ReadAllText);

        var direct = sources.Keys.Where(name => StartsContainer().IsMatch(sources[name])).ToList();
        // A class also starts containers when it borrows the database of one that does.
        var starting = sources.Keys
            .Where(name => direct.Contains(name) || direct.Any(other => Regex.IsMatch(sources[name], $@"\b{other}\.\w")))
            .ToList();

        Assert.NotEmpty(direct);
        var missing = starting.Where(name => !sources[name].Contains("[Collection(DisposableDatabaseServer.CollectionName)]", StringComparison.Ordinal)).ToList();
        Assert.Empty(missing);
    }

    // The shared helper, or a direct docker call as in PostgresConnectionTimeoutTests. The doubled
    // backslash and the escaped quotes keep this file from matching itself.
    [GeneratedRegex("DisposableDatabaseServer\\.Start|\"docker\"")]
    private static partial Regex StartsContainer();

    private static string ProjectDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FinanceManager.Tests.Integration.csproj")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException($"Integration test sources not found above {AppContext.BaseDirectory}.");
    }
}