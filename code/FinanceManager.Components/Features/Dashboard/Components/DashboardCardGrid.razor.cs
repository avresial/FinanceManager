using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace FinanceManager.Components.Features.Dashboard.Components;

/// <summary>
/// The card grid of an overview page. It places the cards in the user's order and has an arrange mode in
/// which cards shrink to tiles that can be dragged, moved with the arrow keys, given a width and hidden. This
/// component owns the order and the row layout; <c>DashboardCardGrid.razor.js</c> only tracks the pointer and keys,
/// reports which card takes which place, and animates the outcome.
/// </summary>
public partial class DashboardCardGrid : ComponentBase, IAsyncDisposable
{
    public const string CardHeight = "390px";

    private ElementReference _board;
    private MudButton? _doneButton;
    private MudIconButton? _customizeButton;
    private IJSObjectReference? _module;
    private DotNetObjectReference<DashboardCardGrid>? _selfReference;
    private IReadOnlyList<string> _defaultOrder = [];
    private bool _isArranging;
    private bool _wasArranging;
    private bool _isDisposed;
    private string? _status;

    // Set when a button changed the layout, so the tiles slide to their new places after the next render.
    private bool _slideAfterRender;
    private string? _focusAfterSlide;

    [Inject] public required DashboardCardVisibilityService CardVisibility { get; set; }
    [Inject] public required IJSRuntime JS { get; set; }
    [Parameter, EditorRequired] public string Page { get; set; } = "dashboard";
    [Parameter, EditorRequired] public IReadOnlyList<DashboardGridCard> Cards { get; set; } = [];
    [Parameter, EditorRequired] public RenderFragment<string> CardContent { get; set; } = default!;
    [Parameter] public RenderFragment? Actions { get; set; }
    [Parameter] public RenderFragment? LoadingContent { get; set; }
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public Func<string, bool>? AutoHidden { get; set; }

    private IEnumerable<DashboardGridCard> OrderedCards =>
        CardVisibility.GetOrder(_defaultOrder, Page).Select(id => Cards.First(card => card.Id == id));

    protected override Task OnParametersSetAsync()
    {
        _defaultOrder = [.. Cards.Select(card => card.Id)];
        return CardVisibility.EnsureLoadedAsync(Page);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_isArranging != _wasArranging)
        {
            _wasArranging = _isArranging;
            await (_isArranging ? EnterArrangeModeAsync() : LeaveArrangeModeAsync());
        }

        if (_slideAfterRender && _module is not null)
        {
            _slideAfterRender = false;
            await _module.InvokeVoidAsync("slide", _board, _focusAfterSlide);
        }
    }

    /// <summary>Called while a card is dragged over another one: it takes that card's place, visible again if it was hidden.</summary>
    [JSInvokable]
    public async Task PlaceCardAsync(string cardId, string targetId)
    {
        await CardVisibility.SetHiddenAsync(cardId, false, Page);
        await CardVisibility.MoveAsync(cardId, targetId, _defaultOrder, Page);
        StateHasChanged();
    }

    /// <summary>Called while a card is dragged over the hidden cards.</summary>
    [JSInvokable]
    public async Task HideCardAsync(string cardId)
    {
        await CardVisibility.SetHiddenAsync(cardId, true, Page);
        StateHasChanged();
    }

    /// <summary>Called for an arrow key on a card's grip: moves it past the next visible card in that direction.</summary>
    [JSInvokable]
    public async Task StepCardAsync(string cardId, int step)
    {
        var visible = VisibleCards();
        var target = visible.FindIndex(card => card.Id == cardId) + step;
        if (target < 0 || target >= visible.Count)
            return;

        await CardVisibility.MoveAsync(cardId, visible[target].Id, _defaultOrder, Page);
        AnnouncePlace(cardId);
        StateHasChanged();
    }

    /// <summary>Called when a dragged card is dropped. The places it passed on the way are not announced.</summary>
    [JSInvokable]
    public void DropCard(string cardId)
    {
        AnnouncePlace(cardId);
        StateHasChanged();
    }

    private void StartArranging()
    {
        _status = null;
        _isArranging = true;
    }

    private void StopArranging() => _isArranging = false;

    private async Task EnterArrangeModeAsync()
    {
        if (_doneButton is not null)
            await _doneButton.FocusAsync();

        _module ??= await JS.InvokeAsync<IJSObjectReference>("import",
            "./_content/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js");
        // The user may have left the mode or the page while the module was loading.
        if (_module is null || _isDisposed || !_isArranging)
            return;

        _selfReference ??= DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("attach", _board, _selfReference);
    }

    private async Task LeaveArrangeModeAsync()
    {
        if (_customizeButton is not null)
            await _customizeButton.FocusAsync();
        if (_module is not null)
            await _module.InvokeVoidAsync("detach", _board);
    }

    private async Task SetHiddenAsync(string cardId, bool isHidden)
    {
        await RememberPlacesAsync();
        await CardVisibility.SetHiddenAsync(cardId, isHidden, Page);
        AnnouncePlace(cardId);
        SlideAfterRender(cardId);
    }

    private async Task SetWidthAsync(DashboardGridCard card, DashboardCardWidth? width)
    {
        await RememberPlacesAsync();
        await CardVisibility.SetWidthAsync(card.Id, width, Page);
        _status = $"{card.Title} width is set to {width.ToName()}";
        // The menu gives the focus back to its button, which stays on the tile.
        SlideAfterRender(null);
    }

    private async Task ResetAsync()
    {
        await RememberPlacesAsync();
        await CardVisibility.ResetAsync(Page);
        _status = "All cards are shown in the default order and width";
        SlideAfterRender(null);
        // Reset is disabled now, so it cannot keep the focus.
        if (_doneButton is not null)
            await _doneButton.FocusAsync();
    }

    private async Task RememberPlacesAsync()
    {
        if (_module is not null)
            await _module.InvokeVoidAsync("remember", _board);
    }

    private void SlideAfterRender(string? focusCardId)
    {
        _slideAfterRender = true;
        _focusAfterSlide = focusCardId;
    }

    private void AnnouncePlace(string cardId)
    {
        var title = Cards.First(card => card.Id == cardId).Title;
        var visible = VisibleCards();
        var index = visible.FindIndex(card => card.Id == cardId);
        _status = index >= 0 ? $"{title} is at position {index + 1} of {visible.Count}"
            : IsHidden(cardId) ? $"{title} is hidden"
            : $"{title} has no data in this period";
    }

    private bool IsHidden(string id) => CardVisibility.IsHidden(id, Page);
    private bool IsAutoHidden(string id) => AutoHidden?.Invoke(id) == true;
    private List<DashboardGridCard> VisibleCards() => [.. OrderedCards.Where(card => !IsHidden(card.Id) && !IsAutoHidden(card.Id))];

    private List<(DashboardGridCard Card, DashboardCardPlacement Medium, DashboardCardPlacement Large)> ArrangeCards()
    {
        var visible = VisibleCards();
        var large = DashboardCardLayout.Arrange([.. visible.Select(LargeSpan)]);
        var medium = DashboardCardLayout.Arrange([.. visible.Select(MediumSpan)]);
        return [.. visible.Select((card, i) => (card, medium[i], large[i]))];
    }

    // A chosen width is exact: the card may not be widened to fill its row.
    private DashboardCardSpan LargeSpan(DashboardGridCard card) =>
        CardVisibility.GetWidth(card, Page) is DashboardCardWidth width ? new((int)width, (int)width) : card.LargeSpan;

    // No card is narrower than half here, so nothing fits beside two thirds. Such a card shares a row at half
    // width and takes its two thirds only when it has the row to itself.
    private DashboardCardSpan MediumSpan(DashboardGridCard card)
    {
        if (CardVisibility.GetWidth(card, Page) is DashboardCardWidth.TwoThirds)
            return new(6, 8);

        var large = LargeSpan(card);
        return new(Math.Max(large.Preferred, 6), Math.Max(large.Max, 6));
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposed = true;
        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _board);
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