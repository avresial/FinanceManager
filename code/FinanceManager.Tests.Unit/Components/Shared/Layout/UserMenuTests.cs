using Bunit;
using FinanceManager.Components.Shared.Layout;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Shared.Layout;

[Trait("Category", "Unit")]
public class UserMenuTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opens_AdminForAdminsOnly_SettingsAndLogOut(bool isAdmin)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var authorization = context.AddAuthorization().SetAuthorized("demo");
        if (isAdmin) authorization.SetRoles("Admin");
        var popovers = context.Render<MudPopoverProvider>();
        var loggedOut = 0;
        var cut = context.Render<UserMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.Name, "demo").Add(x => x.Plan, "Basic plan")
            .Add(x => x.DrawerIsOpen, true).Add(x => x.OnLogOut, () => loggedOut++));

        await cut.Find("[data-testid='nav-user-menu'] button").ClickAsync(new());

        popovers.WaitForAssertion(() => Assert.Equal(isAdmin ? ["Admin", "Settings", "Log out"] : ["Settings", "Log out"],
            popovers.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim())));
        // A line sets Log out apart.
        Assert.Equal("nav-logout", Assert.Single(popovers.FindAll(".fm-user-popover hr")).NextElementSibling?.GetAttribute("data-testid"));
        // Exactly one control, carrying both the name and the state.
        var control = Assert.Single(cut.FindAll("button, [role='button'], [tabindex='0'], [aria-haspopup]"));
        Assert.Equal("true", control.GetAttribute("aria-expanded"));
        Assert.Equal("Account menu demo, Basic plan", control.GetAttribute("aria-label"));
        Assert.Equal("UserSettings", popovers.Find("[data-testid='nav-settings']").GetAttribute("href"));
        await popovers.Find("[data-testid='nav-logout']").ClickAsync(new());
        Assert.Equal(1, loggedOut);
    }

    [Fact]
    public async Task AdminArea_LeadsBackToTheApp()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("demo").SetRoles("Admin");
        var popovers = context.Render<MudPopoverProvider>();
        var cut = context.Render<UserMenu>(parameters => parameters.Add(x => x.Area, NavArea.Admin).Add(x => x.Name, "demo").Add(x => x.Plan, "Basic plan"));

        await cut.Find("[data-testid='nav-user-menu'] button").ClickAsync(new());

        popovers.WaitForAssertion(() => Assert.Equal(["Back to app", "Settings", "Log out"],
            popovers.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim())));
        // app.css hides it with the menu it belongs to.
        Assert.Single(popovers.FindAll(".fm-user-popover [data-testid='nav-finance-manager']"));
        Assert.Equal("/", popovers.Find("[data-testid='nav-finance-manager']").GetAttribute("href"));
    }

    [Theory]
    [InlineData("demo", "Basic plan", "D", "Account menu demo, Basic plan")]
    [InlineData("", "", "", "Account menu")]
    public async Task Collapsed_KeepsTheInitial_AndNamesTheUserInTheLabelAndTooltip(string name, string plan, string initial, string label)
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.AddAuthorization().SetAuthorized("demo");

        var cut = context.Render<UserMenu>(parameters => parameters.Add(x => x.Area, NavArea.App).Add(x => x.Name, name).Add(x => x.Plan, plan));

        var button = cut.Find("button");
        Assert.Equal(initial, cut.Find(".fm-user-face").TextContent.Trim());
        Assert.Equal(label, button.GetAttribute("aria-label"));
        Assert.False(cut.FindComponent<MudTooltip>().Instance.Disabled);
    }
}