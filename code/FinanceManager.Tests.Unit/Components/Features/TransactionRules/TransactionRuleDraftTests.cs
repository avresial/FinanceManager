using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Domain.TransactionRules.Dtos;

namespace FinanceManager.Tests.Unit.Components.Features.TransactionRules;

[Trait("Category", "Unit")]
public class TransactionRuleDraftTests
{
    [Fact]
    public void LoadFrom_RuleWithoutConditionsOrActions_KeepsNoConditionsAndOneEditableAction()
    {
        var draft = new TransactionRuleDraft();
        var rule = Rule() with { IsEnabled = false, StopProcessing = true };

        draft.LoadFrom(rule);

        Assert.Equal(rule.Id, draft.EditingId);
        Assert.False(draft.Enabled);
        Assert.True(draft.StopProcessing);
        Assert.Empty(draft.Conditions);
        Assert.Single(draft.Actions);
    }

    [Fact]
    public void RemoveCondition_CanRemoveTheLastOne_SoAMigratedRuleCanDropItsPlaceholder()
    {
        var draft = new TransactionRuleDraft();
        var only = draft.Conditions[0];

        Assert.True(draft.RemoveCondition(only));
        Assert.Empty(draft.Conditions);
        Assert.False(draft.RemoveCondition(only));
    }

    [Fact]
    public void ToCreateCommand_TrimsNameAndParsesLabels()
    {
        var draft = new TransactionRuleDraft { Name = "  Groceries  " };
        draft.Actions[0].LabelsText = "food, home ,";

        var command = draft.ToCreateCommand();

        Assert.Equal("Groceries", command.Name);
        Assert.Equal(["food", "home"], Assert.Single(command.Actions).Labels);
    }

    [Fact]
    public void LoadFrom_LabelsActionType_KeepsTheLabels()
    {
        var draft = new TransactionRuleDraft();

        draft.LoadFrom(Rule() with { Actions = [new() { Type = "labels", Labels = ["Bills"] }] });

        var action = Assert.Single(draft.ToUpdateCommand().Actions);
        Assert.Equal("SetLabels", action.Type);
        Assert.Equal(["Bills"], action.Labels);
    }

    [Fact]
    public void Reset_ClearsEditingState()
    {
        var draft = new TransactionRuleDraft();
        draft.LoadFrom(Rule());

        draft.Reset();

        Assert.Null(draft.EditingId);
        Assert.False(draft.HasName);
        Assert.True(draft.Enabled);
    }

    private static TransactionRuleDto Rule() =>
        new(Guid.NewGuid(), "Rule", 0, true, false, [], [], DateTime.UtcNow, null);
}