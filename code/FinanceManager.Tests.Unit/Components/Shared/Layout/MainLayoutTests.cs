using Blazored.LocalStorage;
using Bunit;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Components.Features.Transactions.Shared.Services;
using FinanceManager.Components.Shared.Layout;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Shared.Layout;

[Trait("Category", "Unit")]
public class MainLayoutTests
{
    private const string _toggle = "[aria-label='Toggle navigation menu']";
    private const string _more = "[data-testid='nav-more']";
    private readonly Mock<ILocalStorageService> _storage = new();
    private readonly Mock<ILoginService> _login = new();
    private readonly JsonSnapshotService _snapshots = new();
    private readonly WealthApi _wealth = new();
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

    [Fact]
    public async Task FirstVisit_KeepsThePlacesFree_ThenShowsTheAnswer_AndRemembersIt()
    {
        SignIn(1);
        var answer = _wealth.Hold();
        await using (var context = CreateContext(Breakpoint.Lg))
        {
            var cut = context.Render<MainLayout>();
            Assert.Equal("Wealth", Assert.Single(cut.FindAll(".invisible")).GetAttribute("aria-label"));

            answer.SetResult(new WealthHistory(true, false));
            cut.WaitForAssertion(() => Assert.Equal(["Assets"], WealthLinks(cut)));
            Assert.Empty(cut.FindAll(".invisible"));
        }

        // The next visit shows it at once, while the check is still running.
        _wealth.Hold();
        await using var later = CreateContext(Breakpoint.Lg);
        var second = later.Render<MainLayout>();
        Assert.Equal(["Assets"], WealthLinks(second));
        Assert.Empty(second.FindAll(".invisible"));
    }

    [Fact]
    public async Task AnotherUserInTheSameBrowser_NeverGetsTheRememberedAnswer()
    {
        SignIn(1);
        _wealth.Answer = new(true, true);
        await using (var context = CreateContext(Breakpoint.Lg))
        {
            var cut = context.Render<MainLayout>();
            cut.WaitForAssertion(() => Assert.Equal(["Assets", "Liabilities"], WealthLinks(cut)));
        }

        SignIn(2);
        var answer = _wealth.Hold();
        await using var other = CreateContext(Breakpoint.Lg);
        var second = other.Render<MainLayout>();
        Assert.Single(second.FindAll(".invisible"));

        answer.SetResult(new WealthHistory(false, false));
        second.WaitForAssertion(() => Assert.Empty(WealthLinks(second)));
        Assert.Equal([1, 2], _wealth.AskedFor);
    }

    [Fact]
    public async Task FailedCheck_KeepsTheRememberedLinks()
    {
        SignIn(1);
        await _snapshots.SetAsync("wealth-links:v1:1", new FinanceManager.Components.Shared.Models.WealthHistorySnapshot { UserId = 1, HasHadLiabilities = true });
        _wealth.Answer = null;
        await using var context = CreateContext(Breakpoint.Lg);

        var cut = context.Render<MainLayout>();

        cut.WaitForAssertion(() => Assert.Equal([1], _wealth.AskedFor));
        Assert.Equal(["Liabilities"], WealthLinks(cut));
    }

    [Fact]
    public async Task FailedCheck_WithNothingRemembered_ShowsBothLinks_AndRemembersNothing()
    {
        SignIn(1);
        _wealth.Answer = null;
        await using var context = CreateContext(Breakpoint.Lg);

        var cut = context.Render<MainLayout>();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".invisible")));
        Assert.Equal(["Assets", "Liabilities"], WealthLinks(cut));
        Assert.Empty(_snapshots.Keys);
    }

    [Fact]
    public async Task ChangedTransactions_UpdateTheLinks_AndAFailedCheckDoesNot()
    {
        SignIn(1);
        _wealth.Answer = new(false, false);
        await using var context = CreateContext(Breakpoint.Sm);
        var changes = context.Services.GetRequiredService<TransactionDataSynchronizationService>();
        var cut = context.Render<MainLayout>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='bottom-nav-cash-flow-forecast']")));

        _wealth.Answer = new(true, true);
        await cut.InvokeAsync(changes.NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Equal(["Assets", "Liabilities"], WealthLinks(cut)));
        Assert.Single(cut.FindAll("[data-testid='bottom-nav-assets']"));
        Assert.Empty(cut.FindAll("[data-testid='bottom-nav-cash-flow-forecast']"));

        _wealth.Answer = null;
        await cut.InvokeAsync(changes.NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Equal(3, _wealth.AskedFor.Count));
        Assert.Equal(["Assets", "Liabilities"], WealthLinks(cut));
    }

    [Fact]
    public async Task AnOlderCheckThatFinishesLast_IsIgnored()
    {
        SignIn(1);
        var older = _wealth.Hold();
        await using var context = CreateContext(Breakpoint.Lg);
        var cut = context.Render<MainLayout>();

        _wealth.Answer = new(true, true);
        await cut.InvokeAsync(context.Services.GetRequiredService<TransactionDataSynchronizationService>().NotifyTransactionsChangedAsync);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".invisible")));
        await cut.InvokeAsync(() => older.SetResult(new WealthHistory(false, false)));

        Assert.Equal(["Assets", "Liabilities"], WealthLinks(cut));
    }

    private void SignIn(int userId) => _login.Setup(x => x.GetLoggedUser())
        .ReturnsAsync(new UserSession { UserId = userId, UserName = "user", Password = "", UserRole = UserRole.User, Token = "token" });

    private static IEnumerable<string> WealthLinks(IRenderedComponent<MainLayout> cut) =>
        cut.FindAll("[role='group'][aria-label='Wealth'] a").Select(link => link.TextContent.Trim());

    /// <summary>Answers the check; no answer is a failed request.</summary>
    private sealed class WealthApi : HttpMessageHandler
    {
        private TaskCompletionSource<WealthHistory>? _held;

        public WealthHistory? Answer { get; set; } = new(true, true);

        public List<int> AskedFor { get; } = [];

        /// <summary>Lets the next request wait for the returned source.</summary>
        public TaskCompletionSource<WealthHistory> Hold() => _held = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            AskedFor.Add(int.Parse(request.RequestUri!.Segments[^1]));
            var held = Interlocked.Exchange(ref _held, null);
            var answer = held is null ? Answer : await held.Task;
            return answer is null ? new(HttpStatusCode.InternalServerError) : new(HttpStatusCode.OK) { Content = JsonContent.Create(answer) };
        }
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
        context.Services.AddSingleton<ISnapshotService>(_snapshots);
        context.Services.AddSingleton<ISnapshotRefreshCoordinator, SnapshotRefreshCoordinator>();
        context.Services.AddSingleton(new WealthHistoryHttpClient(new HttpClient(_wealth, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") }));
        context.Services.AddSingleton<TransactionDataSynchronizationService>();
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