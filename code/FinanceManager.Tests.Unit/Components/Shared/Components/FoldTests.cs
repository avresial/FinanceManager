using Bunit;
using FinanceManager.Components.Shared.Components;

namespace FinanceManager.Tests.Unit.Components.Shared.Components;

[Trait("Category", "Unit")]
public class FoldTests
{
    [Fact]
    public async Task MountsContentOnFirstOpening_AndKeepsItInertWhenClosed()
    {
        await using var context = new BunitContext();
        var cut = context.Render<Fold>(p => p.Add(x => x.Expanded, false).AddChildContent("<p>Row</p>"));
        Assert.Empty(cut.FindAll("p"));
        Assert.True(cut.Find(".fm-fold").HasAttribute("inert"));

        cut.Render(p => p.Add(x => x.Expanded, true));
        Assert.Single(cut.FindAll("p"));
        Assert.Contains("fm-fold--open", cut.Find(".fm-fold").ClassList);
        Assert.False(cut.Find(".fm-fold").HasAttribute("inert"));

        cut.Render(p => p.Add(x => x.Expanded, false));
        Assert.Single(cut.FindAll("p"));
        Assert.DoesNotContain("fm-fold--open", cut.Find(".fm-fold").ClassList);
        Assert.True(cut.Find(".fm-fold").HasAttribute("inert"));
    }
}