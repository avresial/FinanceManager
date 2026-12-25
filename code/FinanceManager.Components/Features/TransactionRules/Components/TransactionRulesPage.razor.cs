using FinanceManager.Application.TransactionRules.Services;
using FinanceManager.Components.Features.TransactionRules.HttpClients;
using FinanceManager.Components.Features.TransactionRules.Models;
using FinanceManager.Components.Features.TransactionRules.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.TransactionRules;
using FinanceManager.Domain.TransactionRules.Commands;
using FinanceManager.Domain.TransactionRules.Dtos;
using FinanceManager.Domain.TransactionRules.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Utilities;

namespace FinanceManager.Components.Features.TransactionRules.Components;

public partial class TransactionRulesPage : ComponentBase, IAsyncDisposable
{
    private List<TransactionRuleDto> _rules = [];
    private readonly TransactionRuleDraft _draft = new();
    private Guid? _expandedId;
    private Guid? _confirmEnableId;
    private int _switchVersion;
    private bool _isCreating;
    private bool _isReordering;
    private bool _isToggling;
    private bool _testEnabled;
    private int _previewVersion;

    private bool IsBusy => _isSaving || _isTesting || _isReordering || _isToggling || _isApplying || _isPreviewing;
    private List<TransactionRuleDto> Rules => [.. _rules.Where(rule => !Messages.IsDeleted(KeyOf(rule)))];
    private TransactionRuleDto? ExpandedRule => _rules.FirstOrDefault(rule => rule.Id == _expandedId);
    private bool _isLoading = true;
    private bool _isSaving;
    private bool _isTesting;
    private bool _isApplying;
    private bool _isPreviewing;
    private bool _confirmApply;
    private bool _hasLoadError;
    private TransactionRuleApplyResultDto? _applyResult;
    private TransactionRuleEngineResult? _preview;
    private List<TransactionRuleTestResultDto>? _testResults;
    private int _editorVersion;
    private MudForm? _ruleForm;
    private IJSObjectReference? _focusModule;
    private bool _isDisposed;
    private MudButton? _confirmEnableButton;
    private bool _focusConfirmEnable;
    private bool _focusEnableSwitch;
    private string _previewContractor = string.Empty;
    private string _previewDescription = string.Empty;
    private decimal _previewAmount = 100m;
    private TransactionDirection _previewDirection = TransactionDirection.Expense;

    [Inject] public required TransactionRuleHttpClient HttpClient { get; set; }
    [Inject] public required StatusMessages Messages { get; set; }
    [Inject] public required IJSRuntime JsRuntime { get; set; }

    protected override Task OnInitializedAsync()
    {
        Messages.Changed += Refresh;
        return LoadAsync();
    }

    // A rule disappears when it is deleted and comes back after Undo.
    private void Refresh() => _ = InvokeAsync(StateHasChanged);

    private static object KeyOf(TransactionRuleDto rule) => ("rule", rule.Id);

    // The enable switch is re-keyed to snap back off, which destroys the focused element; put focus where the user can continue.
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusConfirmEnable && _confirmEnableButton is not null)
        {
            _focusConfirmEnable = false;
            await _confirmEnableButton.FocusAsync();
        }
        else if (_focusEnableSwitch && _confirmEnableId is null && _expandedId is Guid expandedId)
        {
            _focusEnableSwitch = false;
            try
            {
                _focusModule ??= await JsRuntime.InvokeAsync<IJSObjectReference>("import", "./_content/FinanceManager.Components/Features/TransactionRules/Components/TransactionRulesPage.razor.js");
                await _focusModule.InvokeVoidAsync("focusInside", EnableSwitchId(expandedId));
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // Focus is a convenience; never fail the page over it.
            }
        }
    }

    private static string EnableSwitchId(Guid ruleId) => $"rule-enabled-{ruleId:N}";

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        Messages.Changed -= Refresh;
        if (_focusModule is null) return;

        try
        {
            await _focusModule.DisposeAsync();
        }
        catch (Exception ex) when (ex is JSDisconnectedException or JSException)
        {
            // The circuit or page is already gone.
        }
    }

    private async Task LoadAsync()
    {
        _isLoading = true;
        _hasLoadError = false;
        try
        {
            _rules = (await HttpClient.GetAsync()).OrderBy(rule => rule.Order).ToList();
        }
        catch (Exception)
        {
            if (_isDisposed) return;
            _hasLoadError = true;
            Messages.ShowError("Unable to load the rules.", TryLoadAgainAsync);
        }
        _isLoading = false;
    }

    private async Task TryLoadAgainAsync()
    {
        await LoadAsync();
        StateHasChanged();
    }

    private async Task RefreshAsync()
    {
        if (IsBusy) return;

        await ResetForm();
        _expandedId = null;
        _confirmEnableId = null;
        InvalidatePreview();
        await LoadAsync();
    }

    private async Task BeginCreate()
    {
        if (IsBusy) return;

        await ResetForm();
        _expandedId = null;
        _isCreating = true;
    }

    private async Task ExpandRuleAsync(TransactionRuleDto rule)
    {
        var wasExpanded = _expandedId == rule.Id;
        await ResetForm();
        _confirmEnableId = null;
        _expandedId = wasExpanded ? null : rule.Id;
    }

    private static string DetailId(TransactionRuleDto rule) => $"rule-detail-{rule.Id:N}";

    private async Task SaveAsync()
    {
        if (IsBusy) return;

        if (!_draft.HasName)
        {
            Messages.ShowError("Rule name is required.");
            return;
        }

        if (!await IsEditorValidAsync()) return;

        _isSaving = true;
        try
        {
            TransactionRuleDto? saved;
            if (_draft.EditingId is Guid id)
            {
                saved = await HttpClient.UpdateAsync(id, _draft.ToUpdateCommand());
                if (saved is null) throw new InvalidOperationException();
                Messages.Show("Rule updated.");
            }
            else
            {
                saved = await HttpClient.CreateAsync(_draft.ToCreateCommand());
                if (saved is null) throw new InvalidOperationException();
                Messages.Show("Rule created.");
            }

            _expandedId = saved.Id;
            await ResetForm();
            InvalidatePreview();
            await LoadAsync();
        }
        catch (Exception ex) when (ex is FormatException or TransactionRuleRefusedException)
        {
            Messages.ShowError(ex.Message);
        }
        catch (Exception)
        {
            Messages.ShowError("Unable to save this rule. Check the condition and action values.");
        }
        finally
        {
            _isSaving = false;
        }
    }

    // Required fields (e.g. a condition's text) are flagged inline; the message only points at them.
    private async Task<bool> IsEditorValidAsync()
    {
        if (_ruleForm is null) return true;

        await _ruleForm.ValidateAsync();
        if (_ruleForm.IsValid) return true;

        Messages.ShowError("Fill in the highlighted fields.");
        return false;
    }

    private Task TestSavedRuleAsync(TransactionRuleDto rule) => RunTestAsync(new CreateTransactionRule(
        rule.Name, rule.Conditions, rule.Actions, rule.IsEnabled, rule.StopProcessing));

    private async Task TestAsync()
    {
        if (IsBusy) return;

        if (!_draft.HasName)
        {
            Messages.ShowError("Rule name is required.");
            return;
        }

        if (!await IsEditorValidAsync()) return;

        await RunTestAsync(_draft.ToCreateCommand());
    }

    private async Task RunTestAsync(CreateTransactionRule command)
    {
        if (IsBusy) return;

        _testResults = null;
        _isTesting = true;
        var editorVersion = _editorVersion;
        try
        {
            var results = await HttpClient.TestAsync(command) ?? throw new InvalidOperationException();
            if (editorVersion == _editorVersion)
            {
                _testEnabled = command.IsEnabled;
                _testResults = results;
            }
        }
        catch (Exception)
        {
            if (editorVersion == _editorVersion)
                Messages.ShowError("Unable to test this rule. Check the condition and action values.");
        }
        finally
        {
            _isTesting = false;
        }
    }

    private async Task ToggleAsync(TransactionRuleDto rule, bool enabled)
    {
        if (IsBusy) return;

        // A rule without conditions matches every cash transaction (a migrated rule loses its retired account filter),
        // so enabling it needs an explicit confirmation first.
        if (enabled && rule.Conditions.Count == 0 && _confirmEnableId != rule.Id)
        {
            _confirmEnableId = rule.Id;
            _switchVersion++;
            _focusConfirmEnable = true;
            return;
        }

        await SetEnabledAsync(rule, enabled);
    }

    private Task ConfirmEnableAsync(TransactionRuleDto rule) => SetEnabledAsync(rule, true);

    private void CancelEnable()
    {
        _confirmEnableId = null;
        _switchVersion++;
        _focusEnableSwitch = true;
    }

    private async Task SetEnabledAsync(TransactionRuleDto rule, bool enabled)
    {
        if (IsBusy) return;

        _confirmEnableId = null;
        _focusEnableSwitch = true;
        _isToggling = true;
        try
        {
            if (!await HttpClient.SetEnabledAsync(rule.Id, enabled))
            {
                Messages.ShowError("Unable to update this rule.");
                return;
            }

            EditorChanged();
            InvalidatePreview();
            await LoadAsync();
        }
        catch (Exception)
        {
            Messages.ShowError("Unable to update this rule.");
        }
        finally
        {
            _isToggling = false;
        }
    }

    private async Task DeleteAsync(TransactionRuleDto rule)
    {
        if (IsBusy) return;

        await ResetForm();
        _expandedId = null;
        InvalidatePreview();
        Messages.Delete(KeyOf(rule), rule.Name, async () => await HttpClient.DeleteAsync(rule.Id) ? null : "The server refused it.");
    }

    private async Task MoveAsync(TransactionRuleDto rule, int offset)
    {
        if (IsBusy) return;

        var shown = Rules;
        var target = shown.FindIndex(x => x.Id == rule.Id) + offset;
        if (target < 0 || target >= shown.Count) return;
        _isReordering = true;
        try
        {
            // The server wants every rule it has, so a deleted one is settled first; it may also turn out to stay.
            await Messages.SendDeletesAsync();
            var current = Rules;
            var index = current.FindIndex(x => x.Id == rule.Id);
            var other = current.FindIndex(x => x.Id == shown[target].Id);
            (current[index], current[other]) = (current[other], current[index]);
            var reordered = await HttpClient.ReorderAsync(current.Select(x => x.Id).ToList());
            if (reordered is null)
            {
                Messages.ShowError("Unable to reorder rules.");
                return;
            }

            _rules = reordered.OrderBy(rule => rule.Order).ToList();
            InvalidatePreview();
        }
        catch (Exception)
        {
            Messages.ShowError("Unable to reorder rules.");
        }
        finally
        {
            _isReordering = false;
        }
    }

    private void BeginEdit(TransactionRuleDto rule)
    {
        if (IsBusy) return;

        EditorChanged();
        _expandedId = rule.Id;
        _isCreating = false;
        _draft.LoadFrom(rule);
    }

    private async Task ResetForm()
    {
        EditorChanged();
        _isCreating = false;
        _draft.Reset();
        _testResults = null;
        if (_ruleForm is not null)
            await _ruleForm.ResetValidationAsync();
    }

    private void AddCondition()
    {
        EditorChanged();
        _draft.AddCondition();
    }

    private void RemoveCondition(ConditionEditorModel condition)
    {
        if (_draft.RemoveCondition(condition))
            EditorChanged();
    }

    private void AddAction()
    {
        EditorChanged();
        _draft.AddAction();
    }

    private void RemoveAction(ActionEditorModel action)
    {
        if (_draft.RemoveAction(action))
            EditorChanged();
    }

    private async Task ApplyAsync()
    {
        if (IsBusy) return;

        _isApplying = true;
        _applyResult = null;
        try
        {
            // A rule the user has deleted must not run.
            if (!await Messages.SendDeletesAsync()) return;
            _applyResult = await HttpClient.ApplyAsync(new ApplyTransactionRules(true));
            if (_applyResult is null) throw new InvalidOperationException();
            Messages.Show("Rules applied to existing transactions.");
        }
        catch (Exception)
        {
            Messages.ShowError("Unable to apply rules to existing transactions.");
        }
        finally
        {
            _isApplying = false;
        }
    }

    private async Task PreviewAsync()
    {
        if (IsBusy) return;

        _isPreviewing = true;
        _preview = null;
        var previewVersion = _previewVersion;
        try
        {
            await Messages.SendDeletesAsync();
            var preview = await HttpClient.PreviewAsync(new TransactionRulePreviewFacts(
                _previewContractor, _previewDescription, _previewAmount, _previewDirection, []));
            if (preview is null) throw new InvalidOperationException();
            if (previewVersion == _previewVersion)
                _preview = preview;
        }
        catch (Exception)
        {
            if (previewVersion == _previewVersion)
                Messages.ShowError("Unable to preview the current rules.");
        }
        finally
        {
            _isPreviewing = false;
        }
    }

    private void InvalidatePreview()
    {
        _previewVersion++;
        _preview = null;
    }

    private void OnEditorChanged(FormFieldChangedEventArgs _) => EditorChanged();

    private void EditorChanged()
    {
        _editorVersion++;
        _testResults = null;
    }
}