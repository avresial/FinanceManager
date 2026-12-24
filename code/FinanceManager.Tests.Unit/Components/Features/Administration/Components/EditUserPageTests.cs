using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class EditUserPageTests
{
    [Fact]
    public async Task SaveRoles_Refused_ShowsTheReason()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.UpdateRole(7, UserRole.User)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(users.Object);
        context.Services.AddSingleton(Mock.Of<ILoginService>());
        context.Render<MudPopoverProvider>();
        var page = context.Render<EditUserPage>(parameters => parameters.Add(x => x.UserId, 7));

        var admin = page.FindComponents<MudCheckBox<bool>>().Single(x => x.Instance.Label == "Admin");
        await admin.Find("input").ChangeAsync(new() { Value = false });
        await page.FindAll("button").Single(x => x.TextContent.Trim() == "Save roles").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", page.Find(".mud-alert-message").TextContent.Trim()));
    }
}