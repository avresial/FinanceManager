using FinanceManager.Components.Features.Administration.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.Administration.Components.AiProviders;

/// <summary>
/// The answer order. Dragging uses the script of the overview cards, which only reports which row takes the place of which.
/// </summary>
public partial class AiAnswerOrder : ComponentBase, IAsyncDisposable
{
    private ElementReference _list;
    private IJSObjectReference? _module;
    private DotNetObjectReference<AiAnswerOrder>? _selfReference;
    private bool _isDisposed;

    [Inject] public required IJSRuntime JS { get; set; }
    [Parameter, EditorRequired] public AiProvidersBoard Board { get; set; } = default!;
    /// <summary>The model that was just added; it stands out until its message goes away.</summary>
    [Parameter] public AiModelKey? Added { get; set; }
    [Parameter] public EventCallback<AiPress> OnPress { get; set; }
    /// <summary>A dragged model is over another place; nothing is saved yet.</summary>
    [Parameter] public EventCallback OnDrag { get; set; }
    /// <summary>A model was dropped or moved with an arrow key; the place is where it belongs now.</summary>
    [Parameter] public EventCallback<(AiModelKey Key, int Place)> OnPlace { get; set; }
    [Parameter] public RenderFragment? AddForm { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;

        var module = await JS.InvokeAsync<IJSObjectReference>("import",
            "./_content/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js");
        if (module is null) return;
        // The user may have left the page while the module was loading.
        if (_isDisposed)
        {
            await module.DisposeAsync();
            return;
        }

        _module = module;
        _selfReference = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("attach", _list, _selfReference);
    }

    /// <summary>Called while a row is dragged over another one: it takes that row's place.</summary>
    [JSInvokable]
    public Task PlaceCardAsync(string id, string targetId)
    {
        if (Find(id) is not AiModelKey key || Find(targetId) is not AiModelKey target) return Task.CompletedTask;
        Board.Preview(key, Board.PlaceOf(target));
        return OnDrag.InvokeAsync();
    }

    /// <summary>Called when a dragged row is dropped.</summary>
    [JSInvokable]
    public Task DropCard(string id) => Find(id) is AiModelKey key
        ? OnPlace.InvokeAsync((key, Board.EndPreview(key)))
        : Task.CompletedTask;

    /// <summary>Called for an arrow key on a row's handle.</summary>
    [JSInvokable]
    public Task StepCardAsync(string id, int step)
    {
        if (Find(id) is not AiModelKey key) return Task.CompletedTask;
        var place = Board.PlaceOf(key) + step;
        return place < 0 || place >= Board.Shown.Count ? Task.CompletedTask : OnPlace.InvokeAsync((key, place));
    }

    private AiModelKey? Find(string id) => Board.Shown.FirstOrDefault(key => key.Id == id);

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _list);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, and its listeners with it.
        }
        finally
        {
            _selfReference?.Dispose();
        }
    }
}