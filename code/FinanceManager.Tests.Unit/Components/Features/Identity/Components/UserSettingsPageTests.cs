using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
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
    [Fact]
    public async Task DeleteAccount_Refused_ShowsTheReasonAndStaysSignedIn()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.Delete(7)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "invented.admin@example.test", UserRole = UserRole.Admin, Password = string.Empty });
        using var http = new HttpClient(new RequestCountingHandler(_ => new List<Currency> { DefaultCurrency.PLN })) { BaseAddress = new("http://localhost/") };
        await using var context = new BunitContext();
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
        var page = context.Render<UserSettingsPage>();

        await page.FindComponents<MudTextField<string>>().Single(x => x.Instance.Label?.Contains("delete my account") == true)
            .Find("input").InputAsync(new() { Value = "delete my account" });
        await page.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", messages.Current?.Text));
        login.Verify(x => x.Logout(), Times.Never);
    }
}