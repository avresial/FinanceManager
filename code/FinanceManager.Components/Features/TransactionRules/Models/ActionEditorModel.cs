using FinanceManager.Domain.TransactionRules.Dtos;

namespace FinanceManager.Components.Features.TransactionRules.Models;

/// <summary>Mutable form model for one rule action; converts to and from the API DTO.</summary>
public sealed class ActionEditorModel(int key)
{
    private const string _setLabels = "SetLabels";
    private const string _setContractor = "NormalizeContractor";
    private const string _setDescription = "NormalizeDescription";

    // A stored action without a value clears the text. It can stay so, but nobody should do that by forgetting to type.
    private bool _wasEmpty;

    public ActionKind Kind { get; set; }
    public string Value { get; set; } = string.Empty;
    public List<string> Labels { get; private set; } = [];
    /// <summary>What is typed to find a label, and not chosen yet.</summary>
    public string LabelText { get; set; } = string.Empty;

    public bool HasLabels => Kind is ActionKind.AddLabels or ActionKind.ReplaceLabels;
    public bool HasText => Kind is ActionKind.SetContractor or ActionKind.SetDescription;

    // Names the fields for the focus and for their errors.
    public string KindSpot { get; } = $"action-{key}";
    public string ValueSpot { get; } = $"action-{key}-value";

    public static ActionEditorModel FromDto(int key, TransactionRuleActionDto source)
    {
        // The API reads more than one name for the same action.
        var kind = source.Type.Trim().ToLowerInvariant() switch
        {
            "normalizecontractor" or "contractor" => ActionKind.SetContractor,
            "normalizedescription" or "description" => ActionKind.SetDescription,
            _ when !source.ReplaceExisting => ActionKind.AddLabels,
            _ => source.Labels.Count == 0 ? ActionKind.RemoveLabels : ActionKind.ReplaceLabels,
        };
        var action = new ActionEditorModel(key) { Kind = kind, Value = source.Value ?? string.Empty, Labels = [.. source.Labels] };
        action._wasEmpty = action.HasText ? action.Value.Length == 0 : source.Labels.Count == 0;
        return action;
    }

    public TransactionRuleActionDto ToDto() => new()
    {
        Type = Kind switch
        {
            ActionKind.SetContractor => _setContractor,
            ActionKind.SetDescription => _setDescription,
            _ => _setLabels,
        },
        Value = HasText ? Value.Trim() : null,
        Labels = HasLabels ? [.. Labels] : [],
        ReplaceExisting = Kind is ActionKind.ReplaceLabels or ActionKind.RemoveLabels,
    };

    /// <summary>Another action. What was typed or chosen stays, in case it was the wrong one.</summary>
    public void Change(ActionKind kind)
    {
        Kind = kind;
        _wasEmpty = false;
    }

    /// <summary>Takes a label into the list. Returns false when it was there already.</summary>
    public bool AddLabel(string label)
    {
        LabelText = string.Empty;
        if (Labels.Contains(label, StringComparer.OrdinalIgnoreCase)) return false;
        Labels.Add(label);
        return true;
    }

    /// <summary>
    /// Takes what is typed as labels, as far as they exist. Without <paramref name="known"/> the names cannot be checked here,
    /// so they are all taken and the server checks them.
    /// </summary>
    public void TakeTypedLabels(IReadOnlyList<string>? known)
    {
        List<string> unknown = [];
        foreach (var typed in LabelText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var label = known is null ? typed : known.FirstOrDefault(name => name.Equals(typed, StringComparison.OrdinalIgnoreCase));
            if (label is null) unknown.Add(typed);
            else AddLabel(label);
        }

        LabelText = string.Join(", ", unknown);
    }

    /// <summary>What has to be corrected, by the name of the field.</summary>
    public (string Spot, string Problem)? Validate() => this switch
    {
        { HasLabels: true, LabelText.Length: > 0 } => (ValueSpot, $"There is no label “{LabelText}”."),
        { _wasEmpty: true } => null,
        { HasLabels: true, Labels.Count: 0 } => (ValueSpot, "Choose a label."),
        { HasText: true } when string.IsNullOrWhiteSpace(Value) => (ValueSpot, "Enter the new text."),
        _ => null,
    };

    /// <summary>Everything that is typed or chosen, to tell whether it changed.</summary>
    public string ToText() => string.Join('\u001f', [Kind.ToString(), Value, LabelText, .. Labels]);
}