using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Shared.Components;

/// <summary>
/// Invisible marker below a paged list that asks for the next page once it comes near the viewport. It fires once:
/// render it only while another page can be loaded, so every page gets a new marker. A new marker that is still near
/// the viewport fires straight away, which is how a short page keeps loading until the screen is filled.
/// </summary>
public partial class InfiniteScrollSentinel : IAsyncDisposable
{
    // About a screen ahead, so the next page is usually there before the user reaches the end.
    public const string PreloadMargin = "0px 0px 800px 0px";

    private ElementReference _sentinel;
    private DotNetObjectReference<InfiniteScrollSentinel>? _selfReference;
    private bool _isReached;

    [Inject] public required IJSRuntime JSRuntime { get; set; }

    [Parameter, EditorRequired] public EventCallback OnReached { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _selfReference = DotNetObjectReference.Create(this);
        await JSRuntime.InvokeVoidAsync("financeManager.observeLazyMount", _sentinel, _selfReference, PreloadMargin);
    }

    /// <summary>Called by the browser observer once the marker is near the viewport.</summary>
    [JSInvokable]
    public Task Reveal()
    {
        if (_isReached)
            return Task.CompletedTask;

        _isReached = true;
        return OnReached.InvokeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_selfReference is null)
            return;

        try
        {
            if (!_isReached)
                await JSRuntime.InvokeVoidAsync("financeManager.unobserveLazyMount", _sentinel);
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone, so there is no observer left to release.
        }
        finally
        {
            _selfReference.Dispose();
        }
    }
}