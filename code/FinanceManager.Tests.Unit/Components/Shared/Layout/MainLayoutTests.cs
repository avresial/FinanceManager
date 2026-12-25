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
    private readonly Mock<ILoginService> _login = new();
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

    [Theory]
    [InlineData("Admin/Users", true, "nav-admin-users")]
    [InlineData("admin/users?user=3", true, "nav-admin-users")]
    [InlineData("Admin/Users", false, "nav-transactions")]
    [InlineData("Transactions", true, "nav-transactions")]
    public async Task ShowsTheAdminLinks_OnlyToAdministratorsOnAdminPages(string path, bool isAdmin, string expected)
    {
        await using var context = CreateContext(Breakpoint.Lg, isAdmin);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo(path);

        var cut = context.Render<MainLayout>();

        Assert.Single(cut.FindAll($"[data-testid='{expected}']"));
        Assert.Equal(expected.StartsWith("nav-admin"), cut.FindAll("[data-testid^='nav-admin-']").Count > 0);
    }

    [Fact]
    public async Task CollapsedMenu_StaysCollapsedBetweenTheAreas()
    {
        await using var context = CreateContext(Breakpoint.Lg, isAdmin: true);
        var cut = context.Render<MainLayout>();
        cut.Find(_toggle).Click();

        await cut.InvokeAsync(() => context.Services.GetRequiredService<NavigationManager>().NavigateTo("Admin/Dashboard"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='nav-admin-dashboard']")));
        Assert.False(IsOpen(cut));
    }

    [Fact]
    public async Task AdminLayout_PutsThePageInTheSameShell()
    {
        await using var context = CreateContext(Breakpoint.Lg, isAdmin: true);
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("Admin/Users");

        var cut = context.Render<LayoutView>(parameters => parameters.Add(x => x.Layout, typeof(AdminLayout)).AddChildContent("<p id=\"page\"></p>"));

        Assert.Single(cut.FindComponents<MainLayout>());
        Assert.Single(cut.FindAll("[data-testid='nav-admin-users']"));
        Assert.Single(cut.FindAll(".fm-main #page"));
    }

    [Fact]
    public async Task SigningOut_FirstSendsTheDeleteThatCanStillBeUndone()
    {
        await using var context = CreateContext(Breakpoint.Lg);
        var steps = new List<string>();
        _login.Setup(x => x.Logout()).Callback(() => steps.Add("signed out")).Returns(Task.CompletedTask);
        context.Services.GetRequiredService<StatusMessages>().Delete("rent", "Rent", () =>
        {
            steps.Add("deleted");
            return Task.FromResult<string?>(null);
        });
        var cut = context.Render<MainLayout>();

        await cut.InvokeAsync(() => cut.FindComponent<UserMenu>().Instance.OnLogOut.InvokeAsync());

        Assert.Equal(["deleted", "signed out"], steps);
    }

    private static MudDrawer Drawer(IRenderedComponent<MainLayout> cut) => cut.FindComponent<MudDrawer>().Instance;

    private static bool IsOpen(IRenderedComponent<MainLayout> cut) => Drawer(cut).GetState(x => x.Open);

    private BunitContext CreateContext(Breakpoint breakpoint, bool isAdmin = false)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var authorization = context.AddAuthorization().SetAuthorized("guest");
        if (isAdmin) authorization.SetRoles("Admin");
        context.Services.AddMudServices();
        context.Services.AddSingleton(_login.Object);
        context.Services.AddScoped<StatusMessages>();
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