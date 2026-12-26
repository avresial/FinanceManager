using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Dtos;

namespace FinanceManager.Components.Features.TransactionRules.Models;

/// <summary>
/// The rule being created or edited. A new rule starts with one blank condition and one action.
/// A rule may have no conditions (it then matches every cash transaction, e.g. a migrated rule that lost its
/// retired Account condition) but always keeps at least one action.
/// </summary>
public sealed class TransactionRuleDraft
{
    public const string NameSpot = "name";

    private int _lastKey;
    private readonly string _untouched;

    // Two ways to start, so no primary constructor.
    public TransactionRuleDraft()
    {
        AddCondition();
        AddAction();
        _untouched = ToText();
    }

    public TransactionRuleDraft(TransactionRuleDto rule)
    {
        Name = rule.Name;
        StopProcessing = rule.StopProcessing;
        Conditions.AddRange(rule.Conditions.Select(condition => ConditionEditorModel.FromDto(++_lastKey, condition)));
        Actions.AddRange(rule.Actions.Select(action => ActionEditorModel.FromDto(++_lastKey, action)));
        if (Actions.Count == 0) AddAction();
        _untouched = ToText();
    }

    public string Name { get; set; } = string.Empty;
    public bool StopProcessing { get; set; }
    public List<ConditionEditorModel> Conditions { get; } = [];
    public List<ActionEditorModel> Actions { get; } = [];

    public bool IsDirty => ToText() != _untouched;

    public ConditionEditorModel AddCondition()
    {
        var condition = new ConditionEditorModel(++_lastKey);
        Conditions.Add(condition);
        return condition;
    }

    public ActionEditorModel AddAction()
    {
        var action = new ActionEditorModel(++_lastKey);
        Actions.Add(action);
        return action;
    }

    /// <summary>What has to be corrected, by the name of the field and in the order of the form.</summary>
    public Dictionary<string, string> Validate(IReadOnlyList<string>? knownLabels, bool needsName = true)
    {
        Dictionary<string, string> problems = [];
        if (needsName && string.IsNullOrWhiteSpace(Name)) problems[NameSpot] = "Give the rule a name.";
        foreach (var (spot, problem) in Conditions.SelectMany(condition => condition.Validate())) problems[spot] = problem;
        foreach (var action in Actions)
        {
            if (action.HasLabels) action.TakeTypedLabels(knownLabels);
            if (action.Validate() is (string spot, string problem)) problems[spot] = problem;
        }

        return problems;
    }

    public CreateTransactionRule ToCreateCommand() => new(Name.Trim(), ConditionDtos(), ActionDtos(), true, StopProcessing);

    public UpdateTransactionRule ToUpdateCommand(bool isEnabled) => new(Name.Trim(), ConditionDtos(), ActionDtos(), isEnabled, StopProcessing);

    private List<TransactionRuleConditionDto> ConditionDtos() => [.. Conditions.Select(condition => condition.ToDto())];

    private List<TransactionRuleActionDto> ActionDtos() => [.. Actions.Select(action => action.ToDto())];

    private string ToText() => string.Join('\u001e',
        [Name, StopProcessing.ToString(), .. Conditions.Select(condition => condition.ToText()), "then", .. Actions.Select(action => action.ToText())]);
}