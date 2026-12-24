using FinanceManager.Application.TransactionRules;

namespace FinanceManager.Tests.Unit.Application.TransactionRules;

[Trait("Category", "Unit")]
public sealed class TransactionRuleLabelNamesTests
{
    [Theory]
    [InlineData("""[{"type":"setLabels","labels":["Food"]}]""", """[{"type":"setLabels","labels":["Groceries"]}]""")]
    [InlineData("""[{"type":"labels","labels":["Rent"," fOOD ","Fun"]}]""", """[{"type":"labels","labels":["Rent","Groceries","Fun"]}]""")]
    [InlineData("""[{"Type":" SetLabels ","Labels":["Food"],"extra":1}]""", """[{"Type":" SetLabels ","Labels":["Groceries"],"extra":1}]""")]
    [InlineData("""[{"type":"setLabels","labels":["Groceries","Rent","Food","food"]}]""", """[{"type":"setLabels","labels":["Groceries","Rent"]}]""")]
    [InlineData("""[{"type":"setLabels","labels":["Food","GROCERIES"]}]""", """[{"type":"setLabels","labels":["Groceries"]}]""")]
    [InlineData("""[{"type":"normalizeDescription","value":"Food"},{"type":"setLabels","labels":["Food"]}]""",
        """[{"type":"normalizeDescription","value":"Food"},{"type":"setLabels","labels":["Groceries"]}]""")]
    public void TryRename_ReplacesTheNameInLabelActions(string actionsJson, string expected)
    {
        Assert.True(TransactionRuleLabelNames.TryRename(actionsJson, "Food", "Groceries", out var renamed));
        Assert.Equal(expected, renamed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json Food")]
    [InlineData("""[{"type":"setLabels","labels":["Food"]""")]
    [InlineData("""{"type":"setLabels","labels":["Food"]}""")]
    [InlineData("""["Food",null]""")]
    [InlineData("""[{"type":"setLabels","labels":"Food"}]""")]
    [InlineData("""[{"type":1,"labels":["Food"]}]""")]
    [InlineData("""[{"type":"setLabels","type":"setLabels","labels":["Food"]}]""")]
    [InlineData("""[{"type":"normalizeContractor","value":"Food","labels":["Food"]}]""")]
    [InlineData("""[{"type":"setLabels","labels":["Food court"]}]""")]
    public void TryRename_LeavesAnythingElseAsStored(string actionsJson)
    {
        Assert.False(TransactionRuleLabelNames.TryRename(actionsJson, "Food", "Groceries", out var renamed));
        Assert.Equal(actionsJson, renamed);
    }

    [Fact]
    public void TryRename_ChangingOnlyLetterCase_StoresTheNewSpelling()
    {
        Assert.True(TransactionRuleLabelNames.TryRename("""[{"type":"setLabels","labels":["food"]}]""", "Food", "FOOD", out var renamed));
        Assert.Equal("""[{"type":"setLabels","labels":["FOOD"]}]""", renamed);
    }
}