using FinanceManager.Components.Features.TransactionRules.HttpClients;
using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.TransactionRules.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using MudBlazor;
using System.Text.Json;

namespace FinanceManager.Components.Features.TransactionRules.Components;

/// <summary>One rule, changed or added. It keeps what is typed until the page says that it is saved.</summary>
public partial class RuleCard : ComponentBase, IDisposable
{
    private static readonly TextMatchOperator[] _textMatches =
    [
        TextMatchOperator.Contains, TextMatchOperator.Equals, TextMatchOperator.StartsWith, TextMatchOperator.EndsWith, TextMatchOperator.RegularExpression,
    ];

    private TransactionRuleDraft _draft = new();
    private Dictionary<string, string> _errors = [];
    private List<TransactionRuleTestResultDto>? _results;
    private string? _problem;
    private bool _isTesting;
    private bool _isDiscarded;
    private bool _isAsking;
    private CancellationTokenSource? _testing;

    /// <summary>The rule to change; null to add one. Read once.</summary>
    [Parameter] public TransactionRuleDto? Rule { get; set; }
    /// <summary>The names of all labels, or null while they are not known.</summary>
    [Parameter] public IReadOnlyList<string>? Labels { get; set; }
    /// <summary>Saves the rule. Null when that worked, else a sentence that says why not.</summary>
    [Parameter, EditorRequired] public Func<TransactionRuleDraft, Task<string?>> Save { get; set; } = default!;
    [Parameter] public EventCallback OnDelete { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    /// <summary>Calls the script of the page once the change is on the page.</summary>
    [Parameter, EditorRequired] public Action<string, object?[]> Script { get; set; } = (_, _) => { };

    [Inject] public required TransactionRuleHttpClient Rules { get; set; }
    [Inject] public required IDialogService Dialogs { get; set; }
    [Inject] public required ILogger<RuleCard> Logger { get; set; }

    /// <summary>The rule is being saved, so nothing else may happen to it until it is known how that ended.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Something is typed that is not saved.</summary>
    public bool IsDirty => !_isDiscarded && _draft.IsDirty;

    protected override void OnInitialized()
    {
        if (Rule is not null) _draft = new(Rule);
    }

    // ---- What is typed

    private static string ToText(ChangeEventArgs args) => args.Value?.ToString() ?? string.Empty;

    private static T ToEnum<T>(ChangeEventArgs args) where T : struct, Enum => Enum.Parse<T>(ToText(args));

    private string? Invalid(string spot) => _errors.ContainsKey(spot) ? "true" : null;

    private string? ErrorId(string spot) => _errors.ContainsKey(spot) ? $"rule-{spot}-error" : null;

    private void Type(string spot, Action? change = null)
    {
        change?.Invoke();
        _errors.Remove(spot);
        _problem = null;
        // What was tested is another rule now.
        StopTest();
        _results = null;
    }

    private void ChangeType(ConditionEditorModel condition, string type)
    {
        Type(condition.TypeSpot, () => condition.Type = type);
        _errors.Remove(condition.ValueSpot);
        _errors.Remove(condition.ToSpot);
    }

    private void ChangeMatch(ConditionEditorModel condition, AmountMatch match)
    {
        Type(condition.ValueSpot, () => condition.Match = match);
        _errors.Remove(condition.ToSpot);
    }

    private void AddCondition() => Type(string.Empty, () => Script("focus", [_draft.AddCondition().ValueSpot]));

    private void AddAction() => Type(string.Empty, () => Script("focus", [_draft.AddAction().ValueSpot]));

    private void RemoveCondition(ConditionEditorModel condition)
    {
        ChangeType(condition, condition.Type);
        _draft.Conditions.Remove(condition);
        Script("focus", ["add-condition"]);
    }

    private void RemoveAction(ActionEditorModel action)
    {
        if (_draft.Actions.Count == 1) return;
        Type(action.ValueSpot, () => _draft.Actions.Remove(action));
        Script("focus", ["add-action"]);
    }

    private bool Validate(bool needsName)
    {
        _errors = _draft.Validate(Labels, needsName);
        if (_errors.Count == 0) return true;
        Script("focus", [_errors.Keys.First()]);
        return false;
    }

    /// <summary>Asks before typed text is thrown away. True when there is none, or it may go.</summary>
    public async Task<bool> MayDiscardAsync()
    {
        if (!IsDirty) return true;
        // The question is on its way or open: one is enough.
        if (_isAsking) return false;
        _isAsking = true;
        try
        {
            var dialog = await Dialogs.ShowAsync<DiscardChangesDialog>(string.Empty, new DialogOptions { CloseOnEscapeKey = true, MaxWidth = MaxWidth.ExtraSmall });
            if (await dialog.Result is { Canceled: false })
            {
                _isDiscarded = true;
                return true;
            }
        }
        finally
        {
            _isAsking = false;
        }

        Script("restore", []);
        return false;
    }

    /// <summary>What was to be discarded stays after all, so it is asked about again.</summary>
    public void KeepInput() => _isDiscarded = false;

    /// <summary>What is typed goes without a question.</summary>
    public void Discard() => _isDiscarded = true;

    // ---- Saving and testing

    private async Task SaveAsync()
    {
        if (IsBusy || Rule is not null && !IsDirty || !Validate(needsName: true)) return;
        StopTest();
        _problem = null;
        IsBusy = true;
        _problem = await Save(_draft);
        IsBusy = false;
        if (_problem is not null)
        {
            // The form was out of use meanwhile, which takes the focus away.
            Script("restore", []);
            return;
        }

        Discard();
        await OnClose.InvokeAsync();
    }

    private async Task TestAsync()
    {
        if (IsBusy || _isTesting || !Validate(needsName: false)) return;
        _problem = null;
        _results = null;
        _isTesting = true;
        var testing = _testing = new();
        List<TransactionRuleTestResultDto>? results = null;
        try
        {
            var command = _draft.ToCreateCommand();
            // The server wants a name, but a test needs none.
            results = await Rules.TestAsync(command.Name.Length == 0 ? command with { Name = "New rule" } : command, testing.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (!testing.IsCancellationRequested) Logger.LogWarning(ex, "Failed to test a transaction rule");
        }

        // The rule was changed or the card closed in the meantime.
        if (testing.IsCancellationRequested) return;
        StopTest();
        _results = results;
        if (results is null) _problem = "Couldn’t test the rule. Try again.";
        else Script("reveal", ["results"]);
    }

    private void StopTest()
    {
        _isTesting = false;
        _testing?.Cancel();
        _testing?.Dispose();
        _testing = null;
    }

    public void Dispose() => StopTest();
}