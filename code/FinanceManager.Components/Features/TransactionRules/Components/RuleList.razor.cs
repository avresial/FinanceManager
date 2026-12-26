using FinanceManager.Domain.TransactionRules.Dtos;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace FinanceManager.Components.Features.TransactionRules.Components;

/// <summary>
/// The rules in the order they run. Dragging uses the script of the overview cards, which only reports which row takes the
/// place of which.
/// </summary>
public partial class RuleList : ComponentBase, IAsyncDisposable
{
    private ElementReference _list;
    private IJSObjectReference? _module;
    private DotNetObjectReference<RuleList>? _self;
    private bool _isDisposed;
    private bool _isSliding;

    [Parameter, EditorRequired] public IReadOnlyList<TransactionRuleDto> Rules { get; set; } = [];
    [Parameter] public Guid? OpenId { get; set; }
    [Parameter] public IReadOnlySet<Guid> BusyIds { get; set; } = new HashSet<Guid>();
    [Parameter] public EventCallback<TransactionRuleDto> OnPick { get; set; }
    [Parameter] public EventCallback<TransactionRuleDto> OnToggle { get; set; }
    /// <summary>The first rule takes the place of the second. Nothing is saved yet.</summary>
    [Parameter] public EventCallback<(Guid Id, Guid TargetId)> OnPlace { get; set; }
    /// <summary>The order is final.</summary>
    [Parameter] public EventCallback OnOrdered { get; set; }
    /// <summary>Calls the script of the page once the change is on the page.</summary>
    [Parameter, EditorRequired] public Action<string, object?[]> Script { get; set; } = (_, _) => { };

    [Inject] public required IJSRuntime JS { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isSliding && _module is not null)
        {
            _isSliding = false;
            await _module.InvokeVoidAsync("slide", _list, null);
        }

        if (!firstRender) return;
        var module = await JS.InvokeAsync<IJSObjectReference>("import",
            "./_content/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js");
        if (module is null) return;
        // The page was left while the script was loading.
        if (_isDisposed)
        {
            await module.DisposeAsync();
            return;
        }

        _module = module;
        _self = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("attach", _list, _self);
    }

    private async Task StepAsync(TransactionRuleDto rule, int step)
    {
        // Another quick press may have moved the rule since the button was drawn.
        if (Neighbour(rule.Id, step) is null) return;
        if (_module is not null) await _module.InvokeVoidAsync("remember", _list);
        if (Neighbour(rule.Id, step) is not Guid target) return;
        _isSliding = true;
        await OnPlace.InvokeAsync((rule.Id, target));
        // Moving the row takes the focus from its button, and at an end that button is out of use.
        Script("focusFirst", [$"{(step < 0 ? "up" : "down")}-{rule.Id}", $"{(step < 0 ? "down" : "up")}-{rule.Id}"]);
        await OnOrdered.InvokeAsync();
    }

    private Guid? Neighbour(Guid id, int step)
    {
        var place = Rules.ToList().FindIndex(rule => rule.Id == id);
        return place < 0 || place + step < 0 || place + step >= Rules.Count ? null : Rules[place + step].Id;
    }

    /// <summary>Called while a row is dragged over another one: it takes that row's place.</summary>
    [JSInvokable]
    public Task PlaceCardAsync(string id, string targetId) =>
        Guid.TryParse(id, out var rule) && Guid.TryParse(targetId, out var target) ? OnPlace.InvokeAsync((rule, target)) : Task.CompletedTask;

    /// <summary>Called when a dragged row is dropped.</summary>
    [JSInvokable]
    public Task DropCard(string id) => OnOrdered.InvokeAsync();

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
            _self?.Dispose();
        }
    }
}