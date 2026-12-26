using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;
using System.Globalization;

namespace FinanceManager.Components.Features.TransactionRules.Services;

/// <summary>The words for rules, conditions, actions and what a rule did to a transaction.</summary>
internal static class TransactionRuleText
{
    /// <summary>The first half of the sentence a rule is shown as.</summary>
    public static string DescribeConditions(TransactionRuleDto rule)
    {
        if (rule.Conditions.Count == 0) return "Every transaction";
        var text = string.Join(" and ", rule.Conditions.Select(DescribeCondition));
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string DescribeCondition(TransactionRuleConditionDto source)
    {
        var condition = ConditionEditorModel.FromDto(0, source);
        return condition.Type switch
        {
            ConditionEditorModel.Contractor or ConditionEditorModel.Description =>
                $"{condition.Type.ToLowerInvariant()} {DescribeMatch(condition.MatchOperator)} “{condition.Pattern}”",
            ConditionEditorModel.DirectionOnly => condition.Direction switch
            {
                TransactionDirection.Income => "is income",
                TransactionDirection.Expense => "is an expense",
                _ => "is a transfer",
            },
            ConditionEditorModel.Amount => $"{condition.Direction.ToString().ToLowerInvariant()} is {DescribeMatch(condition.Match)} "
                + (condition.Match == AmountMatch.Between ? $"{Group(source.MinAmount)} and {Group(source.MaxAmount)}" : Group(source.Threshold ?? source.MinAmount ?? source.MaxAmount)),
            _ => "a condition that no longer exists",
        };
    }

    public static string DescribeMatch(TextMatchOperator match) => match switch
    {
        TextMatchOperator.Equals => "equals",
        TextMatchOperator.Contains => "contains",
        TextMatchOperator.StartsWith => "starts with",
        TextMatchOperator.EndsWith => "ends with",
        _ => "matches pattern",
    };

    public static string DescribeMatch(AmountMatch match) => match switch
    {
        AmountMatch.LessThan => "less than",
        AmountMatch.AtMost => "at most",
        AmountMatch.EqualTo => "equal to",
        AmountMatch.AtLeast => "at least",
        AmountMatch.MoreThan => "more than",
        _ => "between",
    };

    public static string DescribeAction(ActionKind kind) => kind switch
    {
        ActionKind.AddLabels => "Add labels",
        ActionKind.ReplaceLabels => "Replace labels with",
        ActionKind.RemoveLabels => "Remove all labels",
        ActionKind.SetContractor => "Rename contractor to",
        _ => "Set description to",
    };

    /// <summary>What one rule did, in one or two words. Its labels are shown beside it.</summary>
    public static string DescribeOutcome(TransactionRuleOutcome outcome) => outcome.Status switch
    {
        TransactionRuleOutcomeStatus.SkippedDisabled => "Off",
        TransactionRuleOutcomeStatus.SkippedAfterStop => "Skipped",
        TransactionRuleOutcomeStatus.NotMatched => "No match",
        _ when !outcome.HasChanges => "No change",
        _ => string.Join(", ", new[] { outcome.Contractor, outcome.Description }.OfType<string>().Select(Quote)
            .Concat(outcome.Labels is { Count: 0 } ? ["no labels"] : [])),
    };

    public static string Quote(string text) => $"“{text}”";

    private static string Group(decimal? amount) => amount?.ToString("#,0.############", CultureInfo.InvariantCulture) ?? "?";
}