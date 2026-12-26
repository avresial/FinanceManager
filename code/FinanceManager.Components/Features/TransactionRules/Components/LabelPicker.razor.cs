using FinanceManager.Components.Features.TransactionRules.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.TransactionRules.Components;

/// <summary>Chooses the labels of one action. While the labels are not known, any name can be typed.</summary>
public partial class LabelPicker : ComponentBase
{
    private readonly string _listId = $"rule-labels-{Guid.NewGuid():N}";
    private ElementReference _input;
    private bool _isOpen;
    private int _active = -1;

    [Parameter, EditorRequired] public ActionEditorModel Action { get; set; } = default!;
    /// <summary>The names of all labels, or null while they are not known.</summary>
    [Parameter] public IReadOnlyList<string>? Labels { get; set; }
    [Parameter] public bool IsInvalid { get; set; }
    [Parameter] public string? DescribedBy { get; set; }
    [Parameter] public EventCallback OnChanged { get; set; }

    [Inject] public required IJSRuntime JS { get; set; }

    private bool HasOptions => _isOpen && Options.Count > 0;

    private List<string> Options =>
    [
        .. (Labels ?? []).Where(label => label.Contains(Action.LabelText.Trim(), StringComparison.OrdinalIgnoreCase)
            && !Action.Labels.Contains(label, StringComparer.OrdinalIgnoreCase))
    ];

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/TransactionRules/Components/LabelPicker.razor.js");
            if (module is not null) await module.InvokeVoidAsync("attach", _input);
        }
        catch (JSException)
        {
            // Without the script the list still works; only the default action of some keys is not held back.
        }
    }

    private void Open() => _isOpen = true;

    private Task TypeAsync(string? value)
    {
        var text = value ?? string.Empty;
        Action.LabelText = text;
        _isOpen = true;
        // A comma ends a label, as it did when they were typed as one text.
        if (text.Contains(',')) Action.TakeTypedLabels(Labels);
        _active = text.Trim().Length > 0 && Options.Count > 0 ? 0 : -1;
        return OnChanged.InvokeAsync();
    }

    private Task HandleKeyAsync(KeyboardEventArgs args)
    {
        switch (args.Key)
        {
            case "ArrowDown":
                _isOpen = true;
                _active = Math.Min(_active + 1, Options.Count - 1);
                break;
            case "ArrowUp":
                _active = Math.Max(_active - 1, 0);
                break;
            case "Escape":
                _isOpen = false;
                break;
            case "Enter" or "NumpadEnter":
                if (HasOptions && _active >= 0) return ChooseAsync(Options[_active]);
                return TakeTypedAsync();
            case "Backspace" when Action.LabelText.Length == 0 && Action.Labels.Count > 0:
                Action.Labels.RemoveAt(Action.Labels.Count - 1);
                return OnChanged.InvokeAsync();
        }

        return Task.CompletedTask;
    }

    private Task ChooseAsync(string label)
    {
        Action.AddLabel(label);
        _isOpen = false;
        _active = -1;
        return OnChanged.InvokeAsync();
    }

    private async Task RemoveAsync(string label)
    {
        Action.Labels.Remove(label);
        await OnChanged.InvokeAsync();
        // The pressed button is gone.
        await _input.FocusAsync(preventScroll: true);
    }

    // What is typed stays when it is no label, so nothing gets lost by going elsewhere.
    private Task LeaveAsync()
    {
        _isOpen = false;
        _active = -1;
        return TakeTypedAsync();
    }

    // When nothing comes of it, what was said about the field still holds.
    private Task TakeTypedAsync()
    {
        var text = Action.LabelText;
        Action.TakeTypedLabels(Labels);
        return Action.LabelText == text ? Task.CompletedTask : OnChanged.InvokeAsync();
    }

    private string OptionId(int index) => $"{_listId}-{index}";
}