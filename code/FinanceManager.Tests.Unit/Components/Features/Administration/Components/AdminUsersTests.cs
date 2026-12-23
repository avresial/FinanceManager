using Bunit;
using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminUsersTests
{
    private const string _login = "invented.user@example.test";

    [Fact]
    public async Task Remove_Cancelled_DeletesNothing()
    {
        var users = new Mock<IUserService>();
        await using var context = Context(users);
        var (page, dialogs) = await OpenRemoveDialog(context);

        Assert.Contains(_login, dialogs.Find(".mud-dialog").TextContent);
        // Escape itself is handled in JavaScript, so only the option can be checked here.
        Assert.True(dialogs.FindComponent<MudDialogContainer>().Instance.GetState(x => x.Options).CloseOnEscapeKey);
        await DialogButton(dialogs, "Cancel").ClickAsync(new MouseEventArgs());

        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        users.Verify(x => x.Delete(It.IsAny<int>()), Times.Never);
        Assert.Contains(_login, page.Markup);
    }

    [Fact]
    public async Task Remove_Confirmed_DeletesTheNamedUserOnce()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.Delete(7)).ReturnsAsync(true);
        await using var context = Context(users);
        var (_, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        dialogs.WaitForAssertion(() => Assert.Empty(dialogs.FindAll(".mud-dialog")));
        users.Verify(x => x.Delete(7), Times.Once);
        users.Verify(x => x.Delete(It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task Remove_ConfirmedButFailed_ShowsErrorAndKeepsUser()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.Delete(7)).ReturnsAsync(false);
        await using var context = Context(users);
        var (page, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Contains("Failed to delete user 7", page.Markup));
        Assert.Contains(_login, page.Markup);
    }

    [Fact]
    public async Task Remove_Refused_ShowsTheReasonAndKeepsUser()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.Delete(7)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        await using var context = Context(users);
        var (page, dialogs) = await OpenRemoveDialog(context);

        await DialogButton(dialogs, "Remove").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", page.Find(".mud-alert-message").TextContent.Trim()));
        Assert.Contains(_login, page.Markup);
    }

    private static async Task<(IRenderedComponent<AdminUsers> Page, IRenderedComponent<MudDialogProvider> Dialogs)> OpenRemoveDialog(BunitContext context)
    {
        var dialogs = context.Render<MudDialogProvider>();
        var page = context.Render<AdminUsers>();
        page.WaitForAssertion(() => Assert.Contains(_login, page.Markup));

        var menu = page.FindComponent<MudMenu>();
        await menu.InvokeAsync(() => menu.Instance.OpenMenuAsync(new MouseEventArgs()));
        var popovers = context.Render<MudPopoverProvider>();
        // The click stays pending until the dialog closes, so it is not awaited here.
        _ = popovers.FindAll(".mud-menu-item").Single(x => x.TextContent.Trim() == "Remove").ClickAsync(new MouseEventArgs());
        dialogs.WaitForAssertion(() => Assert.Single(dialogs.FindAll(".mud-dialog")));
        return (page, dialogs);
    }

    private static AngleSharp.Dom.IElement DialogButton(IRenderedComponent<MudDialogProvider> dialogs, string text) =>
        dialogs.FindAll("button").Single(x => x.TextContent.Trim() == text);

    private static BunitContext Context(Mock<IUserService> users)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(new AdministrationUsersHttpClient(new HttpClient(new Handler()) { BaseAddress = new("http://localhost/") }));
        context.Services.AddSingleton(users.Object);
        return context;
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isCount = request.RequestUri!.AbsolutePath.EndsWith("/GetUsersCount", StringComparison.Ordinal);
            UserDetails[] page = [new() { UserId = 7, Login = _login, RecordCapacity = new() { TotalCapacity = 100, UsedCapacity = 10 } }];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = isCount ? JsonContent.Create(page.Length) : JsonContent.Create(page)
            });
        }
    }
}