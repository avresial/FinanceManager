using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Features.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Identity.Components;

[Trait("Category", "Unit")]
public class UserSettingsPageTests
{
    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    public async Task ChangePassword_AsksForTwelveCharactersOfTheNewOneOnly(int length, bool accepted)
    {
        const string currentPassword = "old-8chr";
        var newPassword = new string('p', length);
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.UpdatePassword(7, newPassword, currentPassword)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, _) = RenderPage(context, users);
        Assert.Contains("At least 12 characters", page.Find("#password").TextContent);

        await Input("Current password", currentPassword);
        await Input("New password", newPassword);
        await Input("Repeat new password", newPassword);
        var save = page.Find("[data-testid=save-password]");

        Assert.Equal(!accepted, save.HasAttribute("disabled"));
        if (accepted)
        {
            await save.ClickAsync(new MouseEventArgs());
            users.Verify(x => x.UpdatePassword(7, newPassword, currentPassword), Times.Once);
        }

        Task Input(string label, string value) => page.FindComponents<MudTextField<string>>()
            .Single(x => x.Instance.Label == label).Find("input").InputAsync(new() { Value = value });
    }

    [Fact]
    public async Task DeleteAccount_Refused_ShowsTheReasonAndStaysSignedIn()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.Delete(7)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        await using var context = new BunitContext();
        var (page, login, messages) = RenderPage(context, users);

        await page.FindComponents<MudTextField<string>>().Single(x => x.Instance.Label?.Contains("delete my account") == true)
            .Find("input").InputAsync(new() { Value = "delete my account" });
        await page.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", messages.Current?.Text));
        login.Verify(x => x.Logout(), Times.Never);
    }

    private static (IRenderedComponent<UserSettingsPage> Page, Mock<ILoginService> Login, StatusMessages Messages) RenderPage(
        BunitContext context, Mock<IUserService> users)
    {
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "invented.admin@example.test", UserRole = UserRole.Admin, Password = string.Empty });
        var http = new HttpClient(new RequestCountingHandler(_ => new List<Currency> { DefaultCurrency.PLN })) { BaseAddress = new("http://localhost/") };
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var messages = context.AddStatusMessages();
        context.Services.AddSingleton(users.Object);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(http));
        context.Services.AddSingleton(new GiftCodeHttpClient(http));
        context.Services.AddSingleton<UserSettingsService>();
        context.Render<MudPopoverProvider>();
        return (context.Render<UserSettingsPage>(), login, messages);
    }
}