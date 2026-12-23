using Bunit;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Pages;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

/// <summary>Assets and Liabilities are always in the menu, so without data the pages explain what belongs there. #1317</summary>
[Trait("Category", "Unit")]
public class OverviewEmptyStateTests
{
    [Fact]
    public async Task Assets_WithoutAny_ExplainsThePage()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasNow: false));
        await AssertEmpty(context.Render<AssetsPage>(), "assets-empty", "/Transactions?dialog=add-entry");
    }

    [Fact]
    public async Task Liabilities_WithoutAny_ExplainsThePage()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasNow: false, history: [0m, 0m]));
        await AssertEmpty(context.Render<LiabilitiesPage>(), "liabilities-empty", "/Transactions?dialog=add-entry&kind=cash");
    }

    [Fact]
    public async Task ACurrentBalance_ShowsTheCards()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasNow: true));
        AssertCards(context.Render<AssetsPage>());
        AssertCards(context.Render<LiabilitiesPage>());
    }

    // Someone who sold everything or paid off a loan can still look at its history.
    [Fact]
    public async Task OnlyAPastBalance_ShowsTheCards()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasNow: false, history: [-500m, 0m]));
        AssertCards(context.Render<AssetsPage>());
        AssertCards(context.Render<LiabilitiesPage>());
    }

    // An error is not "nothing here": the cards report it and offer a retry.
    [Fact]
    public async Task AFailedCheck_ShowsTheCards()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasNow: false, failHistory: true));
        AssertCards(context.Render<AssetsPage>());
        AssertCards(context.Render<LiabilitiesPage>());
    }

    private static Task AssertEmpty<T>(IRenderedComponent<T> cut, string testId, string href) where T : class, IComponent =>
        cut.WaitForAssertionAsync(() =>
        {
            Assert.Equal(href, cut.Find($"[data-testid='{testId}'] a").GetAttribute("href"));
            Assert.Empty(cut.FindComponents<DashboardCardGrid>());
        });

    private static void AssertCards<T>(IRenderedComponent<T> cut) where T : class, IComponent
    {
        Assert.Single(cut.FindComponents<DashboardCardGrid>());
        Assert.Empty(cut.FindAll("[data-testid$='-empty']"));
    }

    private static BunitContext CreateContext(OverviewPresenceHandler handler)
    {
        var context = OverviewPagesInitialRangeTests.CreateContext();
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 1, UserName = "tester", Password = string.Empty, UserRole = UserRole.User });
        context.Services.AddSingleton(login.Object);
        var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        context.Services.AddSingleton(new AssetsHttpClient(client));
        context.Services.AddSingleton(new LiabilitiesHttpClient(client));
        return context;
    }
}