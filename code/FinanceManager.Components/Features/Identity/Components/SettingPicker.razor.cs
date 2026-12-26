using FinanceManager.Components.Features.Identity.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Identity.Components;

/// <summary>Finds one value in a list, in the line of its setting. It opens with the list and has the focus.</summary>
public partial class SettingPicker : IDisposable
{
    private readonly string _listId = $"setting-options-{Guid.NewGuid():N}";
    private ElementReference _input;
    private IReadOnlyList<SettingOption>? _options;
    private int _active = -1;
    private string _text = string.Empty;
    private CancellationTokenSource? _search;
    private bool _isDisposed;

    [Parameter, EditorRequired] public required string Label { get; set; }
    [Parameter, EditorRequired] public required string Placeholder { get; set; }

    /// <summary>Finds the options for a text, which is empty at first. Returns null when it did not work.</summary>
    [Parameter, EditorRequired] public required Func<string, CancellationToken, Task<IReadOnlyList<SettingOption>?>> Search { get; set; }

    /// <summary>The user leaves without a choice; true when the focus has to go back to where it came from.</summary>
    [Parameter] public EventCallback<bool> OnClose { get; set; }

    [Inject] public required IJSRuntime JS { get; set; }

    private bool HasOptions => _options is { Count: > 0 };

    protected override Task OnInitializedAsync() => FindAsync(string.Empty);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        await _input.FocusAsync(preventScroll: true);
        try
        {
            await using var module = await JS.InvokeAsync<IJSObjectReference>("import",
                "./_content/FinanceManager.Components/Features/Identity/Components/SettingPicker.razor.js");
            if (module is not null && !_isDisposed) await module.InvokeVoidAsync("attach", _input);
        }
        catch (JSException)
        {
            // Without the script the list still works; only the default action of some keys is not held back.
        }
    }

    public async Task SearchAgainAsync()
    {
        await _input.FocusAsync(preventScroll: true);
        await FindAsync(_text);
        StateHasChanged();
    }

    private async Task FindAsync(string text)
    {
        _text = text;
        // Enter must not take a line that belongs to the text before.
        _active = -1;
        CancelSearch();
        var search = _search = new();
        try
        {
            var options = await Search(text, search.Token);
            if (search != _search) return;
            _options = options;
            _active = HasOptions && text.Length > 0 ? 0 : -1;
        }
        catch (OperationCanceledException)
        {
            // A newer text or closing the list took its place.
        }
    }

    private async Task HandleKeyAsync(KeyboardEventArgs args)
    {
        switch (args.Key)
        {
            case "ArrowDown" when HasOptions:
                _active = Math.Min(_active + 1, _options!.Count - 1);
                break;
            case "ArrowUp" when HasOptions:
                _active = Math.Max(_active - 1, 0);
                break;
            case "Enter" or "NumpadEnter" when _active >= 0:
                await _options![_active].Choose();
                break;
            // After a search that did not work Tab leads to its Try again, so the field stays.
            case "Tab" when _options is not null:
                await OnClose.InvokeAsync(false);
                break;
        }
    }

    private string OptionId(int index) => $"{_listId}-{index}";

    private void CancelSearch()
    {
        _search?.Cancel();
        _search?.Dispose();
        _search = null;
    }

    public void Dispose()
    {
        _isDisposed = true;
        CancelSearch();
    }
}