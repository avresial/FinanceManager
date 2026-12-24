using Bunit;
using FinanceManager.Components.Shared.Layout;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Layout;

[Trait("Category", "Unit")]
public class BottomNavigationTests
{
    [Theory]
    [InlineData("", "Home")]
    [InlineData("?welcome=1", "Home")]
    [InlineData("Transactions?range=1M", "Transactions")]
    [InlineData("Transactions/Import/cash", "Transactions")]
    [InlineData("subscriptions", "Subscriptions")]
    [InlineData("Assets", "Assets")]
    [InlineData("Liabilities", "More")]
    [InlineData("CashFlowForecast", "More")]
    [InlineData("Alerts", "More")]
    [InlineData("TransactionRules", "More")]
    [InlineData("UserSettings", "More")]
    [InlineData("AssetsReport", null)]
    [InlineData("not-found", null)]
    public async Task MarksTheCurrentPage_OrMoreWhenThePageIsOnlyInTheMenu(string path, string? expected)
    {
        await using var context = CreateContext();

        var cut = context.Render<BottomNavigation>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.CurrentPath, path));

        Assert.Equal(["Home", "Transactions", "Subscriptions", "Assets", "More"], cut.FindAll("nav > *").Select(item => item.TextContent.Trim()));
        Assert.Equal(expected is null ? [] : [expected], cut.FindAll("[aria-current]").Select(item => item.TextContent.Trim()));
    }

    [Theory]
    [InlineData("Admin/Dashboard", "Dashboard")]
    [InlineData("Admin/Users?user=3", "Users")]
    [InlineData("Admin/Assets", "Assets")]
    [InlineData("Admin/Logs", "Logs")]
    [InlineData("Admin/AddAsset", "Assets")]
    [InlineData("Admin/EditAsset/5", "Assets")]
    [InlineData("Admin/EditLabel/5", "More")]
    [InlineData("Admin/GiftCodes", "More")]
    [InlineData("Admin/AiProviders", "More")]
    public async Task AdminArea_HasItsOwnPages(string path, string expected)
    {
        await using var context = CreateContext();

        var cut = context.Render<BottomNavigation>(parameters => parameters.Add(x => x.Area, NavArea.Admin).Add(x => x.CurrentPath, path));

        Assert.Equal(["Dashboard", "Users", "Assets", "Logs", "More"], cut.FindAll("nav > *").Select(item => item.TextContent.Trim()));
        Assert.Equal(expected, Assert.Single(cut.FindAll("[aria-current]")).TextContent.Trim());
    }

    [Fact]
    public async Task More_ReportsTheMenuState_AndTheOpenMenuTakesTheBarOutOfReach()
    {
        await using var context = CreateContext();
        var opened = 0;
        var cut = context.Render<BottomNavigation>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.CurrentPath, "").Add(x => x.OnMore, () => opened++));
        Assert.Equal("false", cut.Find("button").GetAttribute("aria-expanded"));
        Assert.False(cut.Find("nav").HasAttribute("inert"));

        cut.Find("button").Click();
        cut.Render(parameters => parameters.Add(x => x.MenuIsOpen, true));

        Assert.Equal(1, opened);
        Assert.Equal("true", cut.Find("button").GetAttribute("aria-expanded"));
        Assert.True(cut.Find("nav").HasAttribute("inert"));
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }
}