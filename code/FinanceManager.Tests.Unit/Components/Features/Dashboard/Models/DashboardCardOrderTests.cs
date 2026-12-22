using FinanceManager.Components.Features.Dashboard.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class DashboardCardOrderTests
{
    private static readonly string[] _defaults = ["a", "b", "c", "d"];

    [Fact]
    public void Apply_NothingSaved_KeepsDefaultOrder() =>
        Assert.Equal(_defaults, DashboardCardOrder.Apply(_defaults, []));

    [Fact]
    public void Apply_UsesSavedOrder() =>
        Assert.Equal(["d", "b", "a", "c"], DashboardCardOrder.Apply(_defaults, ["d", "b", "a", "c"]));

    [Fact]
    public void Apply_DropsUnknownAndRepeatedIds() =>
        Assert.Equal(["d", "c", "b", "a"], DashboardCardOrder.Apply(_defaults, ["d", "removed", "c", "d", "b", "a"]));

    [Fact]
    public void Apply_NewCard_FollowsItsDefaultPredecessor() =>
        Assert.Equal(["d", "b", "c", "a"], DashboardCardOrder.Apply(_defaults, ["d", "b", "a"]));

    [Fact]
    public void Apply_NewFirstCard_GoesFirst() =>
        Assert.Equal(["a", "d", "c", "b"], DashboardCardOrder.Apply(_defaults, ["d", "c", "b"]));

    [Theory]
    [InlineData("a", "c", "b,c,a,d")]
    [InlineData("d", "b", "a,d,b,c")]
    [InlineData("a", "d", "b,c,d,a")]
    [InlineData("d", "a", "d,a,b,c")]
    [InlineData("b", "b", "a,b,c,d")]
    public void Move_TakesTheTargetsPlace(string cardId, string targetId, string expected) =>
        Assert.Equal(expected.Split(','), DashboardCardOrder.Move(_defaults, cardId, targetId));

    [Theory]
    [InlineData("unknown", "a")]
    [InlineData("a", "unknown")]
    public void Move_UnknownId_KeepsOrder(string cardId, string targetId) =>
        Assert.Equal(_defaults, DashboardCardOrder.Move(_defaults, cardId, targetId));
}