using Bunit;
using FinanceManager.Components.Shared.Components.State;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Shared.Components.State;

[Trait("Category", "Unit")]
public sealed class RedirectToLoginTests : BunitContext
{
    private readonly ManualTimeProvider _clock = new();
    private readonly TaskCompletionSource<UserSession?> _restore = new();

    public RedirectToLoginTests()
    {
        var login = new Mock<ILoginService>();
        login.Setup(service => service.GetLoggedUser()).Returns(_restore.Task);
        Services.AddSingleton(login.Object);
        Services.AddSingleton<TimeProvider>(_clock);
    }

    [Fact]
    public async Task PendingRestore_ShowsPoliteStatusAndAddsWakeUpMessageAfterThreeSeconds()
    {
        var component = Render<RedirectToLogin>();

        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(749));
        Assert.DoesNotContain("Signing you in", component.Markup);

        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(1));
        component.WaitForAssertion(() =>
            Assert.Contains("Signing you in…", component.Find("[role=status]").TextContent));

        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(2249));
        Assert.DoesNotContain("server may be waking up", component.Markup);

        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(1));
        component.WaitForAssertion(() =>
            Assert.Contains("The server may be waking up. This can take a little while.",
                component.Find("[role=status]").TextContent));

        await Renderer.Dispatcher.InvokeAsync(() => _restore.SetResult(new UserSession { UserName = "test", Password = string.Empty, UserRole = UserRole.User }));
        component.WaitForAssertion(() => Assert.DoesNotContain("Signing you in", component.Markup));
        Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task FastMissingSession_RedirectsImmediatelyWithoutStatus()
    {
        var component = Render<RedirectToLogin>();
        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(500));
        await Renderer.Dispatcher.InvokeAsync(() => _restore.SetResult(null));

        component.WaitForAssertion(() =>
            Assert.Equal("http://localhost/login", Services.GetRequiredService<NavigationManager>().Uri));
        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(3000));
        Assert.DoesNotContain("Signing you in", component.Markup);
    }

    [Fact]
    public async Task DisposalWhileWaiting_StopsUpdatesAndPreventsLateRedirect()
    {
        var component = Render<RedirectToLogin>();
        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(750));
        component.WaitForAssertion(() => Assert.Contains("Signing you in", component.Markup));
        var renderCount = component.RenderCount;

        await Renderer.Dispatcher.InvokeAsync(DisposeComponentsAsync);
        await Renderer.Dispatcher.InvokeAsync(() => _clock.Advance(3000));
        await Renderer.Dispatcher.InvokeAsync(() => _restore.SetResult(null));

        Assert.Equal(renderCount, component.RenderCount);
        Assert.Equal("http://localhost/", Services.GetRequiredService<NavigationManager>().Uri);
    }
}