using Blazored.LocalStorage;
using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.App.Components;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Components;
using FinanceManager.Components.Shared.Layout;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using AppComponent = FinanceManager.WebUi.App;

namespace FinanceManager.Tests.Unit.Components.Features.App.Components;

[Trait("Category", "Unit")]
public class NotFoundPageTests
{
    [Fact]
    public async Task UnknownRoute_WhenSignedIn_RendersNotFoundPageInsideMainLayoutWithDashboardLink()
    {
        await using var context = CreateContext(authenticated: true);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/this-does-not-exist");

        var cut = context.Render<AppComponent>();

        Assert.Single(cut.FindComponents<MainLayout>());
        Assert.Empty(cut.FindComponents<NoNavbarLayout>());
        Assert.NotNull(cut.FindComponent<NotFoundPage>());
        Assert.NotNull(cut.FindComponent<EmptyState>());
        Assert.Equal("Page not found", cut.Find("header h1").TextContent.Trim());

        var card = cut.Find("[data-testid='not-found-page']");
        Assert.Equal("This link may be out of date", card.QuerySelector("h2")?.TextContent.Trim());
        Assert.DoesNotContain("Page not found", card.TextContent);
        Assert.Contains("doesn't exist", card.TextContent);

        var dashboardLink = cut.Find("a[data-testid='not-found-dashboard-link']");
        Assert.Equal("/", dashboardLink.GetAttribute("href"));
        Assert.Equal("Back to dashboard", dashboardLink.TextContent.Trim());
        Assert.EndsWith("/this-does-not-exist", navigation.Uri);
    }

    [Fact]
    public async Task UnknownRoute_WhenAnonymous_RendersNotFoundPageWithLandingPageLink()
    {
        await using var context = CreateContext(authenticated: false);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/this-does-not-exist");

        var cut = context.Render<AppComponent>();

        Assert.Single(cut.FindComponents<NoNavbarLayout>());
        Assert.Empty(cut.FindComponents<MainLayout>());
        Assert.NotNull(cut.FindComponent<NotFoundPage>());
        Assert.NotNull(cut.FindComponent<EmptyState>());

        var card = cut.Find("[data-testid='not-found-page']");
        Assert.Equal("Page not found", card.QuerySelector("h1")?.TextContent.Trim());
        Assert.Contains("doesn't exist", card.TextContent);

        var landingLink = cut.Find("a[data-testid='not-found-landing-link']");
        Assert.Equal("/landingpage", landingLink.GetAttribute("href"));
        Assert.Equal("Go to home page", landingLink.TextContent.Trim());
        Assert.EndsWith("/this-does-not-exist", navigation.Uri);
    }

    [Fact]
    public async Task UnknownRoute_OnColdLoad_RestoresSessionBeforeRenderingAndShowsMainLayout()
    {
        var restoreTcs = new TaskCompletionSource<UserSession?>();
        var loginService = new Mock<ILoginService>();
        loginService.Setup(service => service.GetLoggedUser()).Returns(() => restoreTcs.Task);

        await using var context = CreateContext(authenticated: false, loginService.Object, out var auth);
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/AccountDetails");

        var cut = context.Render<AppComponent>();

        // Nothing renders while the one-shot session restore is still in flight (no anonymous flash).
        Assert.Empty(cut.FindComponents<MainLayout>());
        Assert.Empty(cut.FindComponents<NoNavbarLayout>());
        Assert.Empty(cut.FindAll("[data-testid='not-found-page']"));

        auth.SetAuthorized("testuser");
        restoreTcs.SetResult(new UserSession
        {
            UserId = 1,
            UserName = "testuser",
            Password = string.Empty,
            UserRole = UserRole.User,
            Token = "restored-token",
        });

        cut.WaitForAssertion(() =>
        {
            Assert.NotNull(cut.FindComponent<MainLayout>());
            Assert.Empty(cut.FindComponents<NoNavbarLayout>());
            Assert.Equal("Page not found", cut.Find("header h1").TextContent.Trim());
            var dashboardLink = cut.Find("a[data-testid='not-found-dashboard-link']");
            Assert.Equal("/", dashboardLink.GetAttribute("href"));
            Assert.Equal("Back to dashboard", dashboardLink.TextContent.Trim());
        });

        Assert.EndsWith("/AccountDetails", navigation.Uri);
    }

    [Fact]
    public async Task NavigationManagerNotFound_OnMatchedRoute_RendersNotFoundPageInsideMainLayout()
    {
        await using var context = CreateContext(authenticated: true);
        context.ComponentFactories.AddStub<LandingPage>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/landingpage");

        var cut = context.Render<AppComponent>();
        Assert.Empty(cut.FindComponents<NotFoundPage>());

        await cut.InvokeAsync(navigation.NotFound);

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindComponents<MainLayout>());
            Assert.Empty(cut.FindComponents<NoNavbarLayout>());
            Assert.NotNull(cut.FindComponent<NotFoundPage>());
            Assert.Equal("/", cut.Find("a[data-testid='not-found-dashboard-link']").GetAttribute("href"));
        });
        Assert.EndsWith("/landingpage", navigation.Uri);
    }

    private static BunitContext CreateContext(bool authenticated, ILoginService? loginService = null) =>
        CreateContext(authenticated, loginService, out _);

    private static BunitContext CreateContext(bool authenticated, ILoginService? loginService, out BunitAuthorizationContext auth)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;

        auth = context.AddAuthorization();
        if (authenticated)
            auth.SetAuthorized("guest");
        else
            auth.SetNotAuthorized();

        context.Services.AddMudServices();
        context.AddStatusMessages();
        context.Services.AddSingleton(loginService ?? Mock.Of<ILoginService>());
        context.Services.AddSingleton(Mock.Of<IUserService>());
        context.Services.AddSingleton(Mock.Of<ISettingsService>());
        context.Services.AddSingleton(new PageActivityTracker());
        context.Services.AddSingleton(Mock.Of<ILocalStorageService>());
        context.Services.AddSingleton<ISnapshotService, LocalStorageSnapshotService>();
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton(new WealthHistoryHttpClient(new HttpClient { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();

        var viewport = new Mock<IBrowserViewportService>();
        viewport.Setup(v => v.SubscribeAsync(It.IsAny<Guid>(),
                It.IsAny<Func<BrowserViewportEventArgs, Task>>(), It.IsAny<ResizeOptions>(), true))
            .Returns((Guid id, Func<BrowserViewportEventArgs, Task> callback, ResizeOptions options, bool immediate) =>
                callback(new BrowserViewportEventArgs(id, new BrowserWindowSize(), Breakpoint.Lg, true)));
        context.Services.AddSingleton(viewport.Object);

        return context;
    }
}