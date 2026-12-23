using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Pages;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Sections;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

/// <summary>Assets and Liabilities are always in the menu, so without data the pages explain what belongs there. #1317</summary>
[Trait("Category", "Unit")]
public class OverviewEmptyStateTests
{
    [Fact]
    public async Task WithoutTransactions_ThePagesExplainThemselves()
    {
        await using var context = CreateContext(new OverviewPresenceHandler(hasTransactions: false));
        await AssertEmpty(context.Render<AssetsPage>(), "assets-empty", "/Transactions?dialog=add-entry");
        await AssertEmpty(context.Render<LiabilitiesPage>(), "liabilities-empty", "/Transactions?dialog=add-entry&kind=cash");
    }

    // Whatever the balances are: an overdraft paid off within a year leaves only zeros in a yearly series.
    [Fact]
    public async Task WithTransactions_TheDatePickerAndCardsStay_AndNoBalanceIsAskedFor()
    {
        var handler = new OverviewPresenceHandler(hasTransactions: true);
        await using var context = CreateContext(handler);
        var actions = context.Render<SectionOutlet>(parameters => parameters.Add(section => section.SectionName, "page-actions"));

        AssertCards(context.Render<AssetsPage>());
        Assert.Single(actions.FindComponents<Stub<DashboardDatePicker>>());
        await context.DisposeComponentsAsync();
        actions = context.Render<SectionOutlet>(parameters => parameters.Add(section => section.SectionName, "page-actions"));
        AssertCards(context.Render<LiabilitiesPage>());
        Assert.Single(actions.FindComponents<Stub<DashboardDatePicker>>());
        Assert.All(handler.Requests, path => Assert.Equal("/api/TransactionLog/Exists/1", path));
    }

    // An error is not "nothing here": the cards report their own and offer a retry.
    [Fact]
    public async Task AFailedCheck_ShowsTheCards()
    {
        var handler = new OverviewPresenceHandler(hasTransactions: false, fail: true);
        await using var context = CreateContext(handler);
        AssertCards(context.Render<AssetsPage>());
        AssertCards(context.Render<LiabilitiesPage>());
        Assert.Equal(2, handler.Requests.Count);
    }

    // The button leads to the Transactions page, so coming back renders the page anew.
    [Fact]
    public async Task AfterTheFirstTransaction_TheCardsAreBack()
    {
        var handler = new OverviewPresenceHandler(hasTransactions: false);
        await using var context = CreateContext(handler);
        await AssertEmpty(context.Render<AssetsPage>(), "assets-empty", "/Transactions?dialog=add-entry");

        handler.HasTransactions = true;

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
        context.Services.AddSingleton(new TransactionLogHttpClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));
        return context;
    }
}