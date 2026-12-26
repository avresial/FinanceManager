using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceManager.Components.Features.TransactionRules.Models;

/// <summary>Mutable form model for one rule condition; converts to and from the API DTO.</summary>
public sealed class ConditionEditorModel(int key)
{
    public const string Contractor = "Contractor";
    public const string Description = "Description";
    public const string Amount = "Amount";
    public const string DirectionOnly = "Direction";

    public static readonly IReadOnlyList<string> Types = [Contractor, Description, Amount, DirectionOnly];

    public string Type { get; set; } = Contractor;
    public string Pattern { get; set; } = string.Empty;
    public TextMatchOperator MatchOperator { get; set; } = TextMatchOperator.Contains;
    public bool IgnoreCase { get; set; } = true;
    public TransactionDirection Direction { get; set; } = TransactionDirection.Expense;
    public AmountMatch Match { get; set; } = AmountMatch.AtLeast;
    /// <summary>The amount, or the lower end of a range, as it was typed.</summary>
    public string From { get; set; } = string.Empty;
    /// <summary>The upper end of a range as it was typed.</summary>
    public string To { get; set; } = string.Empty;

    public bool IsText => Type is Contractor or Description;

    // Names the fields for the focus and for their errors.
    public string TypeSpot { get; } = $"condition-{key}";
    public string ValueSpot { get; } = $"condition-{key}-value";
    public string ToSpot { get; } = $"condition-{key}-to";

    public static ConditionEditorModel FromDto(int key, TransactionRuleConditionDto source)
    {
        var condition = new ConditionEditorModel(key)
        {
            // The API reads the type in any case. One that no longer exists stays as it is, and the form asks for another.
            Type = Types.FirstOrDefault(type => type.Equals(source.Type.Trim(), StringComparison.OrdinalIgnoreCase)) ?? source.Type,
            Pattern = source.Pattern ?? string.Empty,
            MatchOperator = source.MatchOperator,
            IgnoreCase = source.IgnoreCase,
            Direction = source.Direction,
        };
        if (condition.Type != Amount) return condition;

        // A range that is open on one side means the same as one comparison.
        (condition.Match, var from, var to) = source switch
        {
            { Threshold: decimal threshold } => (ToMatch(source.Comparison), threshold, null),
            { MinAmount: decimal min, MaxAmount: decimal max } => (AmountMatch.Between, min, max),
            { MaxAmount: decimal max } => (AmountMatch.AtMost, max, null),
            _ => (AmountMatch.AtLeast, source.MinAmount, (decimal?)null),
        };
        condition.From = ToInput(from);
        condition.To = ToInput(to);
        return condition;
    }

    public TransactionRuleConditionDto ToDto()
    {
        var condition = new TransactionRuleConditionDto { Type = Type };
        if (IsText)
        {
            condition.Pattern = Pattern.Trim();
            condition.MatchOperator = MatchOperator;
            condition.IgnoreCase = IgnoreCase;
            return condition;
        }

        condition.Direction = Direction;
        if (Type != Amount) return condition;
        if (Match == AmountMatch.Between)
        {
            condition.MinAmount = AmountInput.Parse(From);
            condition.MaxAmount = AmountInput.Parse(To);
            return condition;
        }

        condition.Threshold = AmountInput.Parse(From);
        condition.Comparison = Match switch
        {
            AmountMatch.LessThan => AmountComparison.LessThan,
            AmountMatch.AtMost => AmountComparison.LessThanOrEqual,
            AmountMatch.EqualTo => AmountComparison.Equal,
            AmountMatch.MoreThan => AmountComparison.GreaterThan,
            _ => AmountComparison.GreaterThanOrEqual,
        };
        return condition;
    }

    /// <summary>What has to be corrected, by the name of the field.</summary>
    public IEnumerable<(string Spot, string Problem)> Validate()
    {
        if (!Types.Contains(Type)) yield return (TypeSpot, "This condition no longer exists. Choose another one.");
        else if (IsText)
        {
            if (string.IsNullOrWhiteSpace(Pattern)) yield return (ValueSpot, "Enter the text to look for.");
            else if (MatchOperator == TextMatchOperator.RegularExpression && !IsPattern(Pattern.Trim())) yield return (ValueSpot, "The pattern is not valid.");
        }
        else if (Type == Amount)
        {
            var from = AmountInput.Parse(From);
            if (from is not >= 0) yield return (ValueSpot, "Enter an amount.");
            if (Match != AmountMatch.Between) yield break;
            var to = AmountInput.Parse(To);
            if (to is not >= 0) yield return (ToSpot, "Enter the highest amount.");
            else if (to < from) yield return (ToSpot, "The second amount must be higher.");
        }
    }

    /// <summary>Everything that is typed or chosen, to tell whether it changed.</summary>
    public string ToText() => string.Join('\u001f', Type, Pattern, MatchOperator, IgnoreCase, Direction, Match, From, To);

    private static AmountMatch ToMatch(AmountComparison comparison) => comparison switch
    {
        AmountComparison.LessThan => AmountMatch.LessThan,
        AmountComparison.LessThanOrEqual => AmountMatch.AtMost,
        AmountComparison.Equal => AmountMatch.EqualTo,
        AmountComparison.GreaterThan => AmountMatch.MoreThan,
        _ => AmountMatch.AtLeast,
    };

    // With every digit a decimal can have, so saving does not change it.
    private static string ToInput(decimal? amount) => amount?.ToString("0.############################", CultureInfo.InvariantCulture) ?? string.Empty;

    private static bool IsPattern(string pattern)
    {
        try
        {
            _ = new Regex(pattern);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}