using FinanceManager.Components.Features.Dashboard.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class DashboardCardReplacementsTests
{
    private const string _return = "portfolio-return";
    private const string _attribution = "return-attribution";
    private const string _earnings = "investment-earnings";

    [Theory]
    [InlineData("holdings,portfolio-return,dividends,return-attribution", "holdings,investment-earnings,dividends,return-attribution")]
    [InlineData("return-attribution,holdings,portfolio-return", "return-attribution,holdings,investment-earnings")]
    [InlineData("holdings,return-attribution", "holdings,return-attribution")]
    [InlineData("holdings,investment-earnings", "holdings,investment-earnings")]
    [InlineData("", "")]
    public void Order_ReplacesPortfolioReturnAndKeepsReturnAttribution(string saved, string expected)
    {
        var snapshot = new DashboardCardVisibilitySnapshot { CardOrder = Ids(saved) };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(Ids(expected), snapshot.CardOrder);
    }

    [Theory]
    [InlineData("holdings,portfolio-return", "holdings,investment-earnings")]
    [InlineData("return-attribution", "return-attribution")]
    [InlineData("investment-earnings", "investment-earnings")]
    public void Hidden_FollowsPortfolioReturnOnly(string saved, string expected)
    {
        var snapshot = new DashboardCardVisibilitySnapshot { HiddenCardIds = Ids(saved) };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(Ids(expected), snapshot.HiddenCardIds);
    }

    [Fact]
    public void Width_MovesFromPortfolioReturnAndStaysOnReturnAttribution()
    {
        var snapshot = new DashboardCardVisibilitySnapshot
        {
            CardWidths = new() { [_attribution] = DashboardCardWidth.Third, [_return] = DashboardCardWidth.Full },
        };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(2, snapshot.CardWidths.Count);
        Assert.Equal(DashboardCardWidth.Full, snapshot.CardWidths[_earnings]);
        Assert.Equal(DashboardCardWidth.Third, snapshot.CardWidths[_attribution]);
    }

    private static List<string> Ids(string ids) => [.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries)];
}