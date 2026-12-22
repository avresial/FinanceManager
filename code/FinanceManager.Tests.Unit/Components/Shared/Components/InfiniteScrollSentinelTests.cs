using Bunit;
using FinanceManager.Components.Shared.Components;

namespace FinanceManager.Tests.Unit.Components.Shared.Components;

[Trait("Category", "Unit")]
public class InfiniteScrollSentinelTests
{
    [Fact]
    public async Task Reached_AsksForTheNextPageOnce()
    {
        await using var context = new BunitContext();
        var observe = context.JSInterop.SetupVoid("financeManager.observeLazyMount", _ => true);
        observe.SetVoidResult();
        var reached = 0;
        var cut = context.Render<InfiniteScrollSentinel>(parameters => parameters.Add(p => p.OnReached, () => reached++));
        Assert.Equal(InfiniteScrollSentinel.PreloadMargin, Assert.Single(observe.Invocations).Arguments[2]);
        Assert.Equal(0, reached);

        await cut.InvokeAsync(cut.Instance.Reveal);
        await cut.InvokeAsync(cut.Instance.Reveal);

        Assert.Equal(1, reached);
    }

    [Fact]
    public async Task DisposeBeforeReached_StopsObserving()
    {
        await using var context = new BunitContext();
        context.JSInterop.SetupVoid("financeManager.observeLazyMount", _ => true).SetVoidResult();
        var unobserve = context.JSInterop.SetupVoid("financeManager.unobserveLazyMount", _ => true);
        unobserve.SetVoidResult();

        var cut = context.Render<InfiniteScrollSentinel>();
        await cut.Instance.DisposeAsync();

        Assert.Single(unobserve.Invocations);
    }
}