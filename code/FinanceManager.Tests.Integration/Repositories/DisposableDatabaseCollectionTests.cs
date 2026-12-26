using System.Text.RegularExpressions;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Fails when a test file starts a database container without joining the collection that runs such classes one at a time.</summary>
[Trait("Category", "Integration")]
public sealed partial class DisposableDatabaseCollectionTests
{
    [Fact]
    public void EveryClassThatStartsADatabaseContainer_IsInTheDisposableDatabaseCollection()
    {
        var starting = Directory.EnumerateFiles(ProjectDirectory(), "*Tests.cs", SearchOption.AllDirectories)
            .Where(path => StartsContainer().IsMatch(File.ReadAllText(path)))
            .ToList();

        Assert.NotEmpty(starting);
        Assert.Empty(starting
            .Where(path => !File.ReadAllText(path).Contains("[Collection(DisposableDatabaseServer.CollectionName)]", StringComparison.Ordinal))
            .Select(Path.GetFileName));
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