using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components;

[Trait("Category", "Unit")]
public class DashboardCardGridTests
{
    [Fact]
    public async Task HiddenAndEmptyCards_RearrangeWithBreakpointFillers()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var visibility = new DashboardCardVisibilityService(Mock.Of<ISnapshotService>(),
            Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance);
        context.Services.AddSingleton(visibility);
        await visibility.SetHiddenAsync("hidden", true, "assets");
        DashboardGridCard[] cards =
        [
            new("history", "History", new(12, 12), DashboardCardPreview.Area),
            new("distribution", "Distribution", new(4, 6), DashboardCardPreview.Donut),
            new("hidden", "Hidden", new(6, 12), DashboardCardPreview.Lines),
            new("empty", "Empty", new(4, 6), DashboardCardPreview.List),
        ];
        RenderFragment<string> content = id => builder => builder.AddContent(0, id);
        var cut = context.Render<DashboardCardGrid>(parameters => parameters
            .Add(c => c.Page, "assets").Add(c => c.Cards, cards)
            .Add(c => c.CardContent, content).Add(c => c.AutoHidden, id => id == "empty"));

        var items = cut.FindComponents<MudItem>().Select(item => item.Instance).ToList();
        Assert.Equal(4, items.Count);
        Assert.Equal((12, 12, 12), (items[0].xs, items[0].md, items[0].lg));
        Assert.Equal((12, 6, 6), (items[1].xs, items[1].md, items[1].lg));
        var filler = cut.FindComponents<DashboardRowFiller>().Last().Instance;
        Assert.Equal(6, filler.MediumSpan);
        Assert.Equal(6, filler.LargeSpan);
        Assert.Equal(DashboardCardGrid.CardHeight, filler.Height);
        Assert.DoesNotContain("Hidden", cut.Markup);
        Assert.DoesNotContain("Empty", cut.Markup);
    }

    [Fact]
    public async Task AllHidden_ShowsCustomizeHintWithoutGridItems()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var visibility = new DashboardCardVisibilityService(Mock.Of<ISnapshotService>(),
            Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance);
        context.Services.AddSingleton(visibility);
        await visibility.SetHiddenAsync("history", true, "liabilities");
        var cut = context.Render<DashboardCardGrid>(parameters => parameters
            .Add(c => c.Page, "liabilities")
            .Add(c => c.Cards, [new DashboardGridCard("history", "History", new(12, 12), DashboardCardPreview.Area)])
            .Add(c => c.CardContent, id => builder => builder.AddContent(0, id)));
        Assert.Contains("All cards are hidden", cut.Markup);
        Assert.Empty(cut.FindComponents<MudItem>());
    }

    [Fact]
    public async Task ArrangeMode_ReplacesActionsAndKeepsCardsMounted()
    {
        await using var context = CreateContext();
        var (actions, cut) = RenderGrid(context);
        var cards = cut.FindComponents<CardProbe>().Select(card => card.Instance).ToList();

        actions.Find("[data-testid=arrange-start]").Click();

        Assert.Equal(["a", "b", "c"], TileIds(cut));
        Assert.Empty(actions.FindAll("[data-testid=arrange-start]"));
        // The page's own controls stay rendered, or the date picker would forget the chosen range.
        Assert.Contains("page controls", actions.Markup);
        Assert.All(cut.FindComponents<DashboardCardSlot>(), slot => Assert.Contains("d-none", slot.Markup));

        actions.Find("[data-testid=arrange-done]").Click();

        Assert.Empty(TileIds(cut));
        Assert.All(cut.FindComponents<DashboardCardSlot>(), slot => Assert.DoesNotContain("d-none", slot.Markup));
        Assert.Equal(cards, cut.FindComponents<CardProbe>().Select(card => card.Instance));
    }

    [Fact]
    public async Task PlaceCard_ReordersTilesWithoutRenderingTheCards()
    {
        await using var context = CreateContext();
        var (actions, cut) = RenderGrid(context);
        actions.Find("[data-testid=arrange-start]").Click();
        var cards = cut.FindComponents<CardProbe>().Select(card => card.Instance).ToList();
        var renders = cards.Sum(card => card.Renders);

        await cut.InvokeAsync(() => cut.Instance.PlaceCardAsync("c", "a"));

        Assert.Equal(["c", "a", "b"], TileIds(cut));
        Assert.Equal(renders, cards.Sum(card => card.Renders));
        actions.Find("[data-testid=arrange-done]").Click();
        Assert.Equal(["c", "a", "b"], cut.FindComponents<CardProbe>().Select(card => card.Instance.Id));
        Assert.Equal(cards.OrderBy(card => card.Id), cut.FindComponents<CardProbe>().Select(card => card.Instance).OrderBy(card => card.Id));
    }

    [Fact]
    public async Task HideAndShow_MoveCardBetweenPageAndHiddenList_AndShownCardWaitsForDone()
    {
        await using var context = CreateContext();
        await context.Services.GetRequiredService<DashboardCardVisibilityService>().SetHiddenAsync("b", true, "assets");
        var (actions, cut) = RenderGrid(context);
        actions.Find("[data-testid=arrange-start]").Click();

        cut.Find("[aria-label='Hide A']").Click();
        Assert.Equal(["c"], TileIds(cut));
        Assert.Equal(["a", "b"], HiddenIds(cut));
        Assert.Equal("A is hidden", cut.Find("[role=status]").TextContent);

        cut.Find("[aria-label='Show B']").Click();
        Assert.Equal(["b", "c"], TileIds(cut));
        Assert.Equal("B is at position 1 of 2", cut.Find("[role=status]").TextContent);
        Assert.Equal(["c"], cut.FindComponents<CardProbe>().Select(card => card.Instance.Id));

        actions.Find("[data-testid=arrange-done]").Click();
        Assert.Equal(["b", "c"], cut.FindComponents<CardProbe>().Select(card => card.Instance.Id));
    }

    [Fact]
    public async Task DraggingOverHiddenCardsAndBack_HidesAndShowsTheCard()
    {
        await using var context = CreateContext();
        var (actions, cut) = RenderGrid(context);
        actions.Find("[data-testid=arrange-start]").Click();

        await cut.InvokeAsync(() => cut.Instance.HideCardAsync("a"));
        Assert.Equal(["a"], HiddenIds(cut));

        await cut.InvokeAsync(() => cut.Instance.PlaceCardAsync("a", "c"));
        Assert.Equal(["b", "c", "a"], TileIds(cut));
        Assert.Empty(HiddenIds(cut));
    }

    [Fact]
    public async Task StepCard_SkipsHiddenCardsAndStopsAtTheEnds()
    {
        await using var context = CreateContext();
        await context.Services.GetRequiredService<DashboardCardVisibilityService>().SetHiddenAsync("b", true, "assets");
        var (actions, cut) = RenderGrid(context);
        actions.Find("[data-testid=arrange-start]").Click();

        await cut.InvokeAsync(() => cut.Instance.StepCardAsync("a", -1));
        Assert.Equal(["a", "c"], TileIds(cut));

        await cut.InvokeAsync(() => cut.Instance.StepCardAsync("a", 1));
        Assert.Equal(["c", "a"], TileIds(cut));
        Assert.Equal("A is at position 2 of 2", cut.Find("[role=status]").TextContent);
    }

    [Fact]
    public async Task Reset_IsOfferedOnlyAfterAChange()
    {
        await using var context = CreateContext();
        var (actions, cut) = RenderGrid(context);
        actions.Find("[data-testid=arrange-start]").Click();
        Assert.True(actions.Find("[data-testid=arrange-reset]").HasAttribute("disabled"));
        await cut.InvokeAsync(() => cut.Instance.PlaceCardAsync("c", "a"));
        await cut.InvokeAsync(() => cut.Instance.HideCardAsync("b"));

        actions.Find("[data-testid=arrange-reset]").Click();

        Assert.Equal(["a", "b", "c"], TileIds(cut));
        Assert.Empty(HiddenIds(cut));
        Assert.True(actions.Find("[data-testid=arrange-reset]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task CardWithoutData_IsListedButHasNoTileOrShowButton()
    {
        await using var context = CreateContext();
        var (actions, cut) = RenderGrid(context, autoHidden: "b");

        actions.Find("[data-testid=arrange-start]").Click();

        Assert.Equal(["a", "c"], TileIds(cut));
        Assert.Contains("B · no data in this period", cut.Markup);
        Assert.Empty(cut.FindAll("[aria-label='Show B']"));
    }

    [Fact]
    public async Task RowFiller_OpensArrangeModeAndBecomesADropTarget()
    {
        await using var context = CreateContext();
        var (_, cut) = RenderGrid(context);

        cut.Find(".dashboard-customize-tile").Click();

        Assert.Equal(["a", "b", "c"], TileIds(cut));
        Assert.Empty(cut.FindAll(".dashboard-customize-tile"));
        Assert.All(cut.FindAll("[data-arrange-after]"), gap => Assert.Equal("c", gap.GetAttribute("data-arrange-after")));
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop.SetupModule("./_content/FinanceManager.Components/Features/Dashboard/Components/DashboardCardGrid.razor.js")
            .Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(new DashboardCardVisibilityService(new JsonSnapshotService(),
            Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance));
        return context;
    }

    // Two halves share the first row and the third card leaves a gap beside it.
    private static (IRenderedComponent<SectionOutlet> Actions, IRenderedComponent<DashboardCardGrid> Grid) RenderGrid(
        BunitContext context, string? autoHidden = null)
    {
        DashboardGridCard[] cards =
        [
            new("a", "A", new(6, 6), DashboardCardPreview.Area),
            new("b", "B", new(6, 6), DashboardCardPreview.Bars),
            new("c", "C", new(6, 6), DashboardCardPreview.Donut),
        ];
        var actions = context.Render<SectionOutlet>(parameters => parameters.Add(section => section.SectionName, "page-actions"));
        var grid = context.Render<DashboardCardGrid>(parameters => parameters
            .Add(c => c.Page, "assets").Add(c => c.Cards, cards)
            .Add(c => c.Actions, builder => builder.AddContent(0, "page controls"))
            .Add(c => c.AutoHidden, id => id == autoHidden)
            .Add(c => c.CardContent, id => builder =>
            {
                builder.OpenComponent<CardProbe>(0);
                builder.AddAttribute(1, nameof(CardProbe.Id), id);
                builder.AddAttribute(2, nameof(CardProbe.Model), new object());
                builder.CloseComponent();
            }));
        return (actions, grid);
    }

    private static IEnumerable<string?> TileIds(IRenderedComponent<DashboardCardGrid> grid) =>
        grid.FindAll(".arrange-tile").Select(tile => tile.GetAttribute("data-card-id"));

    private static IEnumerable<string?> HiddenIds(IRenderedComponent<DashboardCardGrid> grid) =>
        grid.FindAll(".hidden-card").Select(card => card.GetAttribute("data-card-id"));

    /// <summary>Stands in for a card. The model parameter makes it re-render whenever its parent does, as real cards do.</summary>
    private sealed class CardProbe : ComponentBase
    {
        [Parameter] public string Id { get; set; } = string.Empty;
        [Parameter] public object? Model { get; set; }

        public int Renders { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            Renders++;
            builder.AddContent(0, Id);
        }
    }
}