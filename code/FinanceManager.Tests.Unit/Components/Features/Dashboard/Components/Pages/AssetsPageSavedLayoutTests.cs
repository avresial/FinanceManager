using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.Dashboard.Components;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Components.Pages;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Components.Features.Portfolio.Components;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

[Trait("Category", "Unit")]
public class AssetsPageSavedLayoutTests
{
    [Fact]
    public async Task Holdings_KeepsSavedPositionAndTwoThirdsWidth()
    {
        var snapshots = new JsonSnapshotService();
        await snapshots.SetAsync("dashboard-card-visibility:assets:0", new DashboardCardVisibilitySnapshot
        {
            CardOrder = ["dividends", "holdings", "assets-history"],
            CardWidths = new() { ["holdings"] = DashboardCardWidth.TwoThirds }
        });
        await using var context = OverviewPagesInitialRangeTests.CreateContext();
        var visibility = new DashboardCardVisibilityService(snapshots, Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance);
        context.Services.AddSingleton(visibility);
        var cut = context.Render<AssetsPage>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<Stub<InvestmentHoldingsCardContainer>>()));
        var card = Assert.Single(cut.FindComponent<DashboardCardGrid>().Instance.Cards, c => c.Id == "holdings");
        Assert.Equal(DashboardCardWidth.TwoThirds, visibility.GetWidth(card, "assets"));
        Assert.Equal(["dividends", "holdings", "assets-history"], visibility.GetOrder(["assets-history", "holdings", "dividends"], "assets"));
    }

    // A layout saved while the page still had the Portfolio return card, which What you earned replaced; Return attribution keeps its own place. #1383 #1556
    [Fact]
    public async Task LayoutWithTheReplacedCard_ShowsWhatYouEarnedInItsPlaceAndKeepsReturnAttribution()
    {
        const string key = "dashboard-card-visibility:assets:0";
        var snapshots = new JsonSnapshotService();
        await snapshots.SetAsync(key, new DashboardCardVisibilitySnapshot
        {
            CardOrder = ["return-attribution", "holdings", "portfolio-return", "assets-history"],
            CardWidths = new() { ["return-attribution"] = DashboardCardWidth.Third },
        });
        await using var context = OverviewPagesInitialRangeTests.CreateContext();
        var visibility = new DashboardCardVisibilityService(snapshots, Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance);
        context.Services.AddSingleton(visibility);

        var cut = context.Render<AssetsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<Stub<InvestmentEarningsCardContainer>>()), TimeSpan.FromSeconds(30));
        string[] defaultOrder = ["assets-history", "holdings", "investment-earnings", "return-attribution"];
        Assert.Equal(["return-attribution", "holdings", "investment-earnings", "assets-history"], visibility.GetOrder(defaultOrder, "assets"));

        await visibility.SetHiddenAsync("holdings", true, "assets");
        var saved = await snapshots.GetAsync<DashboardCardVisibilitySnapshot>(key);
        Assert.NotNull(saved);
        Assert.Equal(["return-attribution", "holdings", "investment-earnings", "assets-history"], saved.CardOrder);
        Assert.Equal([new("return-attribution", DashboardCardWidth.Third)], saved.CardWidths);
    }

    // How much you invest owns the saved id of the old Investment rate card, so the returning card has its own. #1651
    [Fact]
    public async Task ReturningInvestmentRateCard_LeavesSavedChoicesOfHowMuchYouInvestAlone()
    {
        var snapshots = new JsonSnapshotService();
        await snapshots.SetAsync("dashboard-card-visibility:assets:0", new DashboardCardVisibilitySnapshot
        {
            CardOrder = ["investment-rate", "fee-drag", "assets-history"],
            CardWidths = new() { ["investment-rate"] = DashboardCardWidth.Full },
            HiddenCardIds = ["investment-rate"],
        });
        await using var context = OverviewPagesInitialRangeTests.CreateContext();
        var visibility = new DashboardCardVisibilityService(snapshots, Mock.Of<ILoginService>(), NullLogger<DashboardCardVisibilityService>.Instance);
        context.Services.AddSingleton(visibility);

        var cut = context.Render<AssetsPage>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<Stub<InvestmentRateCard>>()), TimeSpan.FromSeconds(30));
        Assert.Empty(cut.FindComponents<Stub<MonthlyInvestingCard>>());
        var cards = cut.FindComponent<DashboardCardGrid>().Instance.Cards;
        Assert.Equal(DashboardCardWidth.Full, visibility.GetWidth(Assert.Single(cards, card => card.Id == "investment-rate"), "assets"));
        Assert.NotEqual(DashboardCardWidth.Full, visibility.GetWidth(Assert.Single(cards, card => card.Id == "salary-investment-rate"), "assets"));
        Assert.Equal(["investment-rate", "salary-investment-rate", "fee-drag", "assets-history"],
            visibility.GetOrder(["assets-history", "investment-rate", "salary-investment-rate", "fee-drag"], "assets"));
    }
}