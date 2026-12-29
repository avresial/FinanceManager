using Bunit;
using Bunit.TestDoubles;
using FinanceManager.Components.Features.Dashboard.Components.Cards.Assets;
using FinanceManager.Components.Features.Dashboard.Components.Pages;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Components.Pages;

[Trait("Category", "Unit")]
public class AssetsPageSavedLayoutTests
{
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
}