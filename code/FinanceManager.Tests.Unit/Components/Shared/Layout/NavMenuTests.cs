using Bunit;
using FinanceManager.Components;
using FinanceManager.Components.Shared.Layout;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Layout;

[Trait("Category", "Unit")]
public class NavMenuTests
{
    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        // No other services: the menu must not depend on data, so no link can appear late.
        context.Services.AddMudServices();
        return context;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Links_AreAllThereFromTheFirstRender_InOrder(bool drawerIsOpen)
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.DrawerIsOpen, drawerIsOpen));

        Assert.Equal(
            [("Dashboard", ""), ("Transactions", "Transactions"), ("Subscriptions", "Subscriptions"), ("Forecast", "CashFlowForecast"),
             ("Assets", "Assets"), ("Liabilities", "Liabilities"), ("Alerts", "Alerts"), ("Automation", "TransactionRules")],
            cut.FindAll("a").Select(link => (link.TextContent.Trim(), link.GetAttribute("href") ?? "")));
    }

    [Fact]
    public async Task AdminArea_HasTheAdminLinks_InTheSameMenu()
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.Admin).Add(x => x.DrawerIsOpen, true));

        Assert.Equal(["People", "Catalog", "System"], cut.FindAll(".fm-nav-heading").Select(heading => heading.TextContent));
        Assert.Equal(
            [("Dashboard", "Admin/Dashboard", "nav-admin-dashboard"), ("Users", "Admin/Users", "nav-admin-users"),
             ("Gift codes", "Admin/GiftCodes", "nav-admin-gift-codes"), ("Labels", "Admin/Labels", "nav-admin-labels"),
             ("Bonds", "Admin/Bonds", "nav-admin-bonds"), ("Assets", "Admin/Assets", "nav-admin-assets"),
             ("Prices", "Admin/Prices", "nav-admin-prices"), ("AI Providers", "Admin/AiProviders", "nav-admin-aiproviders"),
             ("Service Keys", "Admin/ServiceKeys", "nav-admin-servicekeys"), ("Logs", "Admin/Logs", "nav-admin-logs")],
            cut.FindAll("a").Select(link => (link.TextContent.Trim(), link.GetAttribute("href") ?? "", link.GetAttribute("data-testid") ?? "")));
    }

    [Theory]
    [InlineData("Admin/AddLabel", "Labels")]
    [InlineData("Admin/EditLabel/5", "Labels")]
    [InlineData("Admin/AddBondDetails", "Bonds")]
    [InlineData("Admin/AddAsset", "Assets")]
    [InlineData("Admin/EditAsset/5?tab=1", "Assets")]
    public async Task EditPages_MarkTheirList(string path, string expected)
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.Admin).Add(x => x.CurrentPath, path).Add(x => x.DrawerIsOpen, true));

        Assert.Equal(expected, Assert.Single(cut.FindAll("a[aria-current]")).TextContent.Trim());
    }

    [Fact]
    public async Task Groups_ShowTheirNames_AndDividersWhenCollapsed()
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.DrawerIsOpen, true));
        Assert.Equal(["Money", "Wealth", "Tools"], cut.FindAll(".fm-nav-heading").Select(heading => heading.TextContent));
        Assert.Empty(cut.FindComponents<MudDivider>());

        cut.Render(parameters => parameters.Add(x => x.DrawerIsOpen, false));
        Assert.Empty(cut.FindAll(".fm-nav-heading"));
        Assert.Equal(3, cut.FindComponents<MudDivider>().Count);
        Assert.Equal(["Money", "Wealth", "Tools"], cut.FindAll("[role='group']").Select(group => group.GetAttribute("aria-label")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkTooltips_OnlyWorkWhenCollapsed(bool drawerIsOpen)
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.DrawerIsOpen, drawerIsOpen));

        var tooltips = cut.FindComponents<MudTooltip>().Select(tooltip => tooltip.Instance).Skip(1).ToList();
        Assert.Equal(["Dashboard", "Transactions", "Subscriptions", "Forecast", "Assets", "Liabilities", "Alerts", "Automation"], tooltips.Select(tooltip => tooltip.Text));
        Assert.All(tooltips, tooltip => Assert.Equal(drawerIsOpen, tooltip.Disabled));
    }

    [Theory]
    [InlineData(true, "FinanceManager")]
    [InlineData(false, "FM")]
    public async Task Branding_ExposesVersionOnlyThroughFocusableTooltip(bool drawerIsOpen, string brandText)
    {
        await using var context = CreateContext();

        var cut = context.Render<NavMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.DrawerIsOpen, drawerIsOpen));

        var brand = cut.Find("[data-testid='nav-brand']");
        Assert.Equal(brandText, brand.TextContent);
        Assert.Equal($"FinanceManager, version {ApplicationVersion.Version}", brand.GetAttribute("aria-label"));
        Assert.Equal("0", brand.GetAttribute("tabindex"));
        Assert.Equal($"Version {ApplicationVersion.Version}", cut.FindComponents<MudTooltip>()[0].Instance.Text);
        Assert.DoesNotContain(ApplicationVersion.Version, brand.TextContent);
    }
}