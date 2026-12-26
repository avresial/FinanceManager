using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Components.Features.TransactionRules.Services;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;

namespace FinanceManager.Tests.Unit.Components.Features.TransactionRules;

[Trait("Category", "Unit")]
public class TransactionRuleDraftTests
{
    private static readonly string[] _labels = ["Groceries", "Travel"];

    [Fact]
    public void New_HasOneConditionAndOneAction_AndIsNotDirty()
    {
        var draft = new TransactionRuleDraft();

        Assert.Single(draft.Conditions);
        Assert.Single(draft.Actions);
        Assert.False(draft.IsDirty);
        Assert.True(draft.ToCreateCommand().IsEnabled);
    }

    [Fact]
    public void RuleWithoutConditionsOrActions_KeepsNoConditions_AndGetsAnActionToFillIn()
    {
        var draft = new TransactionRuleDraft(Rule() with { StopProcessing = true });

        Assert.Empty(draft.Conditions);
        Assert.Single(draft.Actions);
        Assert.True(draft.StopProcessing);
        Assert.False(draft.IsDirty);
    }

    [Fact]
    public void IsDirty_FollowsWhatIsTyped_AndEndsWhenItIsTakenBack()
    {
        var draft = new TransactionRuleDraft(Rule() with { Conditions = [new() { Type = "Contractor", Pattern = "Reed" }] });

        draft.Conditions[0].Pattern = "Reeds";
        Assert.True(draft.IsDirty);
        draft.Conditions[0].Pattern = "Reed";
        Assert.False(draft.IsDirty);
        draft.Actions[0].LabelText = "Tra";
        Assert.True(draft.IsDirty);
    }

    [Fact]
    public void EveryStoredRule_IsWrittenBackAsItWas()
    {
        var rule = Rule() with
        {
            StopProcessing = true,
            Conditions =
            [
                new() { Type = "Contractor", Pattern = "Reed", MatchOperator = TextMatchOperator.EndsWith, IgnoreCase = false },
                new() { Type = "Description", Pattern = "^a+$", MatchOperator = TextMatchOperator.RegularExpression },
                new() { Type = "Amount", MinAmount = 10, MaxAmount = 50.5m, Direction = TransactionDirection.Income },
                new() { Type = "Amount", Threshold = 7.0000000000001m, Comparison = AmountComparison.GreaterThan, Direction = TransactionDirection.Transfer },
                new() { Type = "Direction", Direction = TransactionDirection.Expense },
            ],
            Actions =
            [
                new() { Type = "SetLabels", Labels = ["Travel"] },
                new() { Type = "SetLabels", Labels = ["Groceries"], ReplaceExisting = true },
                new() { Type = "SetLabels", ReplaceExisting = true },
                new() { Type = "NormalizeContractor", Value = "Reed Mill" },
                new() { Type = "NormalizeDescription", Value = "Paper" },
            ],
        };

        var draft = new TransactionRuleDraft(rule);
        var command = draft.ToUpdateCommand(false);

        Assert.Empty(draft.Validate(_labels));
        Assert.False(command.IsEnabled);
        Assert.True(command.StopProcessing);
        Assert.Equal(rule.Conditions.Select(Describe), command.Conditions.Select(Describe));
        Assert.Equal(rule.Actions.Select(Describe), command.Actions.Select(Describe));

        static string Describe(object part) => System.Text.Json.JsonSerializer.Serialize(part);
    }

    [Theory]
    [InlineData(null, 50, AmountMatch.AtMost, AmountComparison.LessThanOrEqual)]
    [InlineData(50, null, AmountMatch.AtLeast, AmountComparison.GreaterThanOrEqual)]
    public void RangeOpenOnOneSide_IsShownAsOneComparison(int? min, int? max, AmountMatch match, AmountComparison comparison)
    {
        var condition = ConditionEditorModel.FromDto(1, new() { Type = "Amount", MinAmount = min, MaxAmount = max });

        Assert.Equal(match, condition.Match);
        Assert.Equal("50", condition.From);
        Assert.Equal((50m, comparison), (condition.ToDto().Threshold!.Value, condition.ToDto().Comparison));
    }

    [Theory]
    [InlineData("1,250.50", 1250.50)]
    [InlineData("1250,5", 1250.5)]
    public void Amount_CanBeTypedEitherWay(string text, double expected)
    {
        var condition = new ConditionEditorModel(1) { Type = ConditionEditorModel.Amount, From = text };

        Assert.Empty(condition.Validate());
        Assert.Equal((decimal)expected, condition.ToDto().Threshold);
    }

    [Theory]
    [InlineData("", "", "Enter an amount.|Enter the highest amount.")]
    [InlineData("-1", "5", "Enter an amount.")]
    [InlineData("10", "5", "The second amount must be higher.")]
    [InlineData("5", "5", "")]
    public void Range_NeedsBothAmounts_InOrder(string from, string to, string problems)
    {
        var condition = new ConditionEditorModel(1) { Type = ConditionEditorModel.Amount, Match = AmountMatch.Between, From = from, To = to };

        Assert.Equal(problems, string.Join('|', condition.Validate().Select(problem => problem.Problem)));
    }

    [Fact]
    public void Validate_NamesEveryFieldToCorrect_InTheOrderOfTheForm()
    {
        var draft = new TransactionRuleDraft { Name = " " };
        draft.AddCondition().MatchOperator = TextMatchOperator.RegularExpression;
        draft.Conditions[1].Pattern = "(";
        draft.AddAction().Kind = ActionKind.SetContractor;

        Assert.Equal(["Give the rule a name.", "Enter the text to look for.", "The pattern is not valid.", "Choose a label.", "Enter the new text."], draft.Validate(_labels).Values);
        Assert.Equal(4, draft.Validate(_labels, needsName: false).Count);
    }

    [Fact]
    public void ConditionThatNoLongerExists_AsksForAnotherOne()
    {
        var draft = new TransactionRuleDraft(Rule() with { Conditions = [new() { Type = "Account" }], Actions = [new() { Type = "SetLabels", Labels = ["Travel"] }] });

        Assert.Equal("This condition no longer exists. Choose another one.", Assert.Single(draft.Validate(_labels)).Value);
    }

    [Fact]
    public void TypedLabels_AreTakenByTheirStoredName_AndUnknownOnesRefused()
    {
        var draft = new TransactionRuleDraft { Name = "Food" };
        draft.Conditions.Clear();
        draft.Actions[0].LabelText = "groceries, Travel, Zoo";

        Assert.Equal("There is no label “Zoo”.", Assert.Single(draft.Validate(_labels)).Value);
        Assert.Equal(["Groceries", "Travel"], draft.Actions[0].Labels);
        Assert.Equal("Zoo", draft.Actions[0].LabelText);
    }

    [Fact]
    public void TypedLabels_AreAllTaken_WhileTheNamesAreNotKnown()
    {
        var draft = new TransactionRuleDraft { Name = "  Food " };
        draft.Conditions.Clear();
        draft.Actions[0].LabelText = "food, home ,food";

        Assert.Empty(draft.Validate(null));
        Assert.Equal("Food", draft.ToCreateCommand().Name);
        Assert.Equal(["food", "home"], Assert.Single(draft.ToCreateCommand().Actions).Labels);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void StoredEmptyText_MayStay_ButNobodyCanForgetToType(string stored)
    {
        var draft = new TransactionRuleDraft(Rule() with { Actions = [new() { Type = "NormalizeDescription", Value = stored }] });
        Assert.Empty(draft.Validate(_labels));

        draft.Actions[0].Change(ActionKind.SetContractor);

        Assert.Equal("Enter the new text.", Assert.Single(draft.Validate(_labels)).Value);
    }

    [Fact]
    public void Sentence_NamesEveryCondition()
    {
        var rule = Rule() with
        {
            Conditions =
            [
                new() { Type = "Contractor", Pattern = "Reed", MatchOperator = TextMatchOperator.StartsWith },
                new() { Type = "Amount", MinAmount = 1000, MaxAmount = 2000, Direction = TransactionDirection.Expense },
                new() { Type = "Direction", Direction = TransactionDirection.Income },
                new() { Type = "Account" },
            ],
        };

        Assert.Equal("Contractor starts with “Reed” and expense is between 1,000 and 2,000 and is income and a condition that no longer exists",
            TransactionRuleText.DescribeConditions(rule));
        Assert.Equal("Every transaction", TransactionRuleText.DescribeConditions(Rule()));
    }

    private static TransactionRuleDto Rule() => new(Guid.NewGuid(), "Rule", 0, true, false, [], [], DateTime.UnixEpoch, null);
}