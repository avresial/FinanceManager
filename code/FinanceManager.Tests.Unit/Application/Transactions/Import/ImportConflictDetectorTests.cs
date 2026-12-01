using FinanceManager.Application.Transactions.Import;

namespace FinanceManager.Tests.Unit.Application.Transactions.Import;

[Trait("Category", "Unit")]
public class ImportConflictDetectorTests
{
    private record Row(int Key, string Label);

    [Fact]
    public void GetImportsMissingFromExisting_ReportsTheTrailingSurplus_WithExistingMatchCountAndSample()
    {
        Row[] imports = [new(1, "a"), new(1, "b"), new(1, "c"), new(2, "d")];
        Row[] existing = [new(1, "x")];

        var surplus = ImportConflictDetector.GetImportsMissingFromExisting(imports, existing, i => i.Key, e => e.Key).ToList();

        Assert.Equal(["b", "c", "d"], surplus.Select(x => x.Import.Label));
        Assert.Equal([1, 1, 0], surplus.Select(x => x.ExistingMatchCount));
        Assert.Equal(["x", "x", null], surplus.Select(x => x.ExistingSample?.Label));
    }

    [Fact]
    public void GetImportsMissingFromExisting_WhenExistingHasAtLeastAsMany_ReportsNothing()
    {
        Row[] imports = [new(1, "a"), new(1, "b")];
        Row[] existing = [new(1, "x"), new(1, "y"), new(1, "z")];

        Assert.Empty(ImportConflictDetector.GetImportsMissingFromExisting(imports, existing, i => i.Key, e => e.Key));
    }

    [Fact]
    public void GetExactMatches_PairsTheSmallerCountOfEachKey()
    {
        Row[] imports = [new(1, "a"), new(1, "b"), new(2, "c")];
        Row[] existing = [new(1, "x")];

        var matches = ImportConflictDetector.GetExactMatches(imports, existing, i => i.Key, e => e.Key).ToList();

        var match = Assert.Single(matches);
        Assert.Equal(("a", "x"), (match.Import.Label, match.Existing.Label));
    }
}