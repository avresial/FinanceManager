using FinanceManager.Components.Features.Dashboard.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class DashboardCardReplacementsTests
{
    private const string _return = "portfolio-return";
    private const string _attribution = "return-attribution";
    private const string _earnings = "investment-earnings";

    [Theory]
    [InlineData("holdings,portfolio-return,dividends,return-attribution", "holdings,investment-earnings,dividends")]
    [InlineData("return-attribution,holdings,portfolio-return", "investment-earnings,holdings")]
    [InlineData("holdings,return-attribution", "holdings,investment-earnings")]
    [InlineData("holdings,investment-earnings", "holdings,investment-earnings")]
    [InlineData("", "")]
    public void Order_ShowsTheNewCardOnceInThePlaceOfTheFirstOldOne(string saved, string expected)
    {
        var snapshot = new DashboardCardVisibilitySnapshot { CardOrder = Ids(saved) };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(Ids(expected), snapshot.CardOrder);
    }

    [Theory]
    [InlineData("holdings,portfolio-return,return-attribution", "holdings,investment-earnings")]
    [InlineData("holdings,portfolio-return", "holdings")]
    [InlineData("return-attribution", "")]
    [InlineData("investment-earnings", "investment-earnings")]
    public void Hidden_OnlyWhenBothOldCardsWereHidden(string saved, string expected)
    {
        var snapshot = new DashboardCardVisibilitySnapshot { HiddenCardIds = Ids(saved) };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(Ids(expected), snapshot.HiddenCardIds);
    }

    [Theory]
    [InlineData("", DashboardCardWidth.Full)]
    [InlineData("return-attribution,portfolio-return", DashboardCardWidth.Third)]
    public void Width_IsTheOneOfTheFirstOldCard(string order, DashboardCardWidth expected)
    {
        var snapshot = new DashboardCardVisibilitySnapshot
        {
            CardOrder = Ids(order),
            CardWidths = new() { [_attribution] = DashboardCardWidth.Third, [_return] = DashboardCardWidth.Full, ["holdings"] = DashboardCardWidth.Half },
        };

        DashboardCardReplacements.Apply(snapshot);

        Assert.Equal(2, snapshot.CardWidths.Count);
        Assert.Equal(expected, snapshot.CardWidths[_earnings]);
        Assert.Equal(DashboardCardWidth.Half, snapshot.CardWidths["holdings"]);
    }

    private static List<string> Ids(string ids) => [.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries)];
}