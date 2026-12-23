using Blazored.LocalStorage;
using Bunit;
using FinanceManager.Components.Shared.Layout;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Layout;

[Trait("Category", "Unit")]
public class MainLayoutTests
{
    private const string _toggle = "[aria-label='Toggle navigation menu']";
    private const string _more = "[data-testid='nav-more']";
    private readonly Mock<ILocalStorageService> _storage = new();
    private Func<Breakpoint, Task> _resize = _ => Task.CompletedTask;

    [Fact]
    public async Task Desktop_HasTheSideMenuAndNoBar()
    {
        await using var context = CreateContext(Breakpoint.Md);

        var cut = context.Render<MainLayout>();

        Assert.Equal(DrawerVariant.Mini, Drawer(cut).Variant);
        Assert.True(IsOpen(cut));
        Assert.Empty(cut.FindComponents<BottomNavigation>());
        Assert.Single(cut.FindAll(_toggle));
    }

    [Fact]
    public async Task Phone_HasTheBar_AndMoreReplacesTheMenuButton()
    {
        await using var context = CreateContext(Breakpoint.Sm);

        var cut = context.Render<MainLayout>();
        Assert.Equal(DrawerVariant.Temporary, Drawer(cut).Variant);
        Assert.False(IsOpen(cut));
        Assert.True(cut.Find(".fm-menu-drawer").HasAttribute("inert"));
        Assert.True(cut.FindComponent<MudFocusTrap>().Instance.Disabled);
        Assert.Empty(cut.FindAll(_toggle));

        cut.Find(_more).Click();
        Assert.True(IsOpen(cut));
        Assert.False(cut.Find(".fm-menu-drawer").HasAttribute("inert"));
        Assert.True(cut.Find(".fm-main").HasAttribute("inert"));
        Assert.False(cut.FindComponent<MudFocusTrap>().Instance.Disabled);

        cut.Find(".fm-menu-drawer").KeyDown("Escape");
        Assert.False(IsOpen(cut));
        Assert.False(cut.Find(".fm-main").HasAttribute("inert"));
    }

    [Fact]
    public async Task PhoneMenu_ClosesWhenAPageOpens()
    {
        await using var context = CreateContext(Breakpoint.Xs);
        var cut = context.Render<MainLayout>();
        cut.Find(_more).Click();

        await cut.InvokeAsync(() => context.Services.GetRequiredService<NavigationManager>().NavigateTo("Alerts"));

        cut.WaitForAssertion(() => Assert.False(IsOpen(cut)));
        cut.WaitForAssertion(() => Assert.Equal("More", cut.Find(".fm-bottom-nav [aria-current]").TextContent.Trim()));
    }

    [Fact]
    public async Task CollapsedMenu_IsStored_AndSurvivesAPhoneWidth()
    {
        await using var context = CreateContext(Breakpoint.Lg);
        var cut = context.Render<MainLayout>();

        cut.Find(_toggle).Click();
        Assert.False(IsOpen(cut));
        _storage.Verify(x => x.SetItemAsync("navMenuCollapsed", true, It.IsAny<CancellationToken>()), Times.Once);

        await cut.InvokeAsync(() => _resize(Breakpoint.Xs));
        cut.Find(_more).Click();
        await cut.InvokeAsync(() => _resize(Breakpoint.Lg));
        Assert.False(IsOpen(cut));

        cut.Find(_toggle).Click();
        Assert.True(IsOpen(cut));
        _storage.Verify(x => x.SetItemAsync("navMenuCollapsed", false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CollapsedMenu_IsRestoredOnLoad()
    {
        _storage.Setup(x => x.GetItemAsync<bool>("navMenuCollapsed", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        await using var context = CreateContext(Breakpoint.Lg);

        Assert.False(IsOpen(context.Render<MainLayout>()));
    }

    [Fact]
    public async Task UnavailableStorage_LeavesTheMenuWorking()
    {
        _storage.Setup(x => x.GetItemAsync<bool>(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        _storage.Setup(x => x.SetItemAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        await using var context = CreateContext(Breakpoint.Lg);
        var cut = context.Render<MainLayout>();
        Assert.True(IsOpen(cut));

        cut.Find(_toggle).Click();

        Assert.False(IsOpen(cut));
    }

    private static MudDrawer Drawer(IRenderedComponent<MainLayout> cut) => cut.FindComponent<MudDrawer>().Instance;

    private static bool IsOpen(IRenderedComponent<MainLayout> cut) => Drawer(cut).GetState(x => x.Open);

    private BunitContext CreateContext(Breakpoint breakpoint)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.AddAuthorization().SetAuthorized("guest");
        context.Services.AddMudServices();
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        context.Services.AddSingleton(Mock.Of<IUserService>());
        context.Services.AddSingleton(Mock.Of<ISettingsService>());
        context.Services.AddSingleton(_storage.Object);
        context.Services.AddSingleton(new PageActivityTracker());
        var viewport = new Mock<IBrowserViewportService>();
        viewport.Setup(v => v.SubscribeAsync(It.IsAny<Guid>(),
                It.IsAny<Func<BrowserViewportEventArgs, Task>>(), It.IsAny<ResizeOptions>(), true))
            .Returns((Guid id, Func<BrowserViewportEventArgs, Task> callback, ResizeOptions options, bool immediate) =>
            {
                _resize = size => callback(new BrowserViewportEventArgs(id, new BrowserWindowSize(), size, false));
                return _resize(breakpoint);
            });
        context.Services.AddSingleton(viewport.Object);
        return context;
    }
}