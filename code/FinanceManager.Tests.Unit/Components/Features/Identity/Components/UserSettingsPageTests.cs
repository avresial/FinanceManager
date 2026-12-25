using Bunit;
using FinanceManager.Components.Features.Assets.HttpClients;
using FinanceManager.Components.Features.Currencies.HttpClients;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Identity.Services;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Exceptions;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Unit.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using System.Net;
using System.Net.Http.Json;

namespace FinanceManager.Tests.Unit.Components.Features.Identity.Components;

[Trait("Category", "Unit")]
public class UserSettingsPageTests
{
    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public async Task ChangePassword_AsksForTwelveCharactersOfTheNewOneOnly(int length, bool accepted)
    {
        const string currentPassword = "old-8chr";
        var newPassword = new string('p', length);
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.UpdatePassword(7, newPassword, currentPassword)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, _, _) = RenderPage(context, users);
        Assert.Empty(page.FindAll("#password input"));
        await page.Find("[aria-label='Change password']").ClickAsync(new MouseEventArgs());
        Assert.Contains("Use 12 to 128 characters", page.Find("#password").TextContent);

        await Input("Current password", currentPassword);
        await Input("New password", newPassword);
        await Input("Repeat new password", newPassword);
        var save = page.Find("[data-testid=save-password]");

        Assert.Equal(!accepted, save.HasAttribute("disabled"));
        if (accepted)
        {
            await page.Find("#password form").SubmitAsync();
            users.Verify(x => x.UpdatePassword(7, newPassword, currentPassword), Times.Once);
        }

        Task Input(string label, string value) => page.Find($"input[aria-label='{label}']").InputAsync(new() { Value = value });
    }

    [Fact]
    public async Task DeleteAccount_Refused_ShowsTheReasonAndStaysSignedIn()
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User { UserId = 7, Login = "invented.admin@example.test", UserRole = UserRole.Admin, CreationDate = DateTime.UtcNow });
        users.Setup(x => x.Delete(7)).ThrowsAsync(new AdministratorProtectedException("Invented reason."));
        await using var context = new BunitContext();
        var (page, login, messages, dialogs) = RenderPage(context, users);

        Assert.Empty(dialogs.FindAll("input"));
        await page.Find(".delete-account").ClickAsync(new MouseEventArgs());
        await dialogs.FindComponents<MudTextField<string>>().Single(x => x.Instance.Label?.Contains("delete my account") == true)
            .Find("input").InputAsync(new() { Value = "delete my account" });
        await dialogs.FindAll("button").Single(x => x.TextContent.Trim() == "Delete account").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => Assert.Equal("Invented reason.", messages.Current?.Text));
        login.Verify(x => x.Logout(), Times.Never);
    }

    [Fact]
    public async Task Currency_CanRetryAndUndo()
    {
        var users = CreateUsers();
        var pln = DefaultCurrency.PLN;
        var usd = DefaultCurrency.USD;
        users.SetupSequence(x => x.UpdatePreferredCurrency(7, usd.Id)).ReturnsAsync(false).ReturnsAsync(true);
        users.Setup(x => x.UpdatePreferredCurrency(7, pln.Id)).ReturnsAsync(true);
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users);
        var settings = context.Services.GetRequiredService<UserSettingsService>();

        await page.Find("#settings-currency").ChangeAsync(new() { Value = usd.Id.ToString() });
        Assert.Equal("Try again", messages.Current?.ActionName);
        Assert.Equal(pln.Id, settings.GetCurrency().Id);

        await messages.ActAsync(messages.Current!);
        Assert.Equal("Undo", messages.Current?.ActionName);
        Assert.Equal(usd.Id, settings.GetCurrency().Id);

        await messages.ActAsync(messages.Current!);
        Assert.Equal(pln.Id, settings.GetCurrency().Id);
        users.Verify(x => x.UpdatePreferredCurrency(7, pln.Id), Times.Once);
    }

    [Fact]
    public async Task Benchmark_FailedLoadKeepsTheSavedBenchmarkUntilItCanBeResolved()
    {
        var oldBenchmark = new InstrumentSearchResultDto(42, "FERN", "Demo Market", "PLN", "Fern Index");
        var newBenchmark = new InstrumentSearchResultDto(43, "FLORA", "Demo Market", "PLN", "Flora Index");
        var users = CreateUsers(oldBenchmark.ListingId);
        users.Setup(x => x.UpdatePreferredBenchmark(7, It.IsAny<long?>())).ReturnsAsync(true);
        var failed = false;
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
        {
            if (request.RequestUri?.AbsolutePath != "/api/investments/instruments/listings/42") return null;
            if (failed) return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(oldBenchmark) };
            failed = true;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });

        Assert.Contains("Unavailable", page.Find(".setting-rows").TextContent);
        Assert.Empty(page.FindAll("[aria-label*='Change benchmark']"));
        Assert.Equal("Try again", messages.Current?.ActionName);
        await messages.ActAsync(messages.Current!);

        await page.Find("[aria-label*='Change benchmark']").ClickAsync(new MouseEventArgs());
        var picker = page.FindComponent<MudAutocomplete<InstrumentSearchResultDto>>();
        await page.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(newBenchmark));
        Assert.Equal("Undo", messages.Current?.ActionName);
        await messages.ActAsync(messages.Current!);

        users.Verify(x => x.UpdatePreferredBenchmark(7, oldBenchmark.ListingId), Times.Once);
        users.Verify(x => x.UpdatePreferredBenchmark(7, null), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AiApps_DisplaysTheAddressWhenEnabled(bool enabled)
    {
        var users = CreateUsers();
        await using var context = new BunitContext();
        var (page, _, messages, _) = RenderPage(context, users, request =>
            !enabled && request.RequestUri?.AbsolutePath == "/.well-known/mcp.json"
                ? new HttpResponseMessage(HttpStatusCode.NotFound) : null);

        Assert.Equal("/connect/mcp", page.Find(".ai-address a").GetAttribute("href"));
        Assert.Null(messages.Current);
        if (!enabled)
        {
            Assert.Contains("Not enabled", page.Find(".ai-address").TextContent);
            Assert.Empty(page.FindAll(".ai-address button"));
            return;
        }

        Assert.Contains("https://finance.example.test/mcp", page.Find(".ai-address").TextContent);
        await page.Find(".ai-address button").ClickAsync(new MouseEventArgs());
        Assert.Equal("https://finance.example.test/mcp", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
        Assert.Equal("Address copied.", messages.Current?.Text);
    }

    private static Mock<IUserService> CreateUsers(long? benchmarkId = null)
    {
        var users = new Mock<IUserService>();
        users.Setup(x => x.GetUser(7)).ReturnsAsync(new User
        {
            UserId = 7,
            Login = "demo@example.test",
            CreationDate = DateTime.UnixEpoch,
            PreferredCurrencyId = DefaultCurrency.PLN.Id,
            PreferredBenchmarkListingId = benchmarkId
        });
        return users;
    }

    private static (IRenderedComponent<UserSettingsPage> Page, Mock<ILoginService> Login, StatusMessages Messages, IRenderedComponent<MudDialogProvider> Dialogs) RenderPage(
        BunitContext context, Mock<IUserService> users, Func<HttpRequestMessage, HttpResponseMessage?>? respond = null)
    {
        var login = new Mock<ILoginService>();
        login.Setup(x => x.GetLoggedUser()).ReturnsAsync(new UserSession { UserId = 7, UserName = "invented.admin@example.test", UserRole = UserRole.Admin, Password = string.Empty });
        users.Setup(x => x.GetRecordCapacity(7)).ReturnsAsync(new RecordCapacity { TotalCapacity = 10_000 });
        var http = new HttpClient(new SettingsHandler(respond)) { BaseAddress = new("http://localhost/") };
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        var messages = context.AddStatusMessages();
        context.Services.AddSingleton(http);
        context.Services.AddSingleton(users.Object);
        context.Services.AddSingleton(login.Object);
        context.Services.AddSingleton(new CurrencyHttpClient(http));
        context.Services.AddSingleton(new InstrumentSearchHttpClient(http));
        context.Services.AddSingleton(new GiftCodeHttpClient(http));
        context.Services.AddSingleton<UserSettingsService>();
        context.Render<MudPopoverProvider>();
        var dialogs = context.Render<MudDialogProvider>();
        return (context.Render<UserSettingsPage>(), login, messages, dialogs);
    }

    private sealed class SettingsHandler(Func<HttpRequestMessage, HttpResponseMessage?>? respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(respond?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri?.AbsolutePath == "/.well-known/mcp.json"
                    ? JsonContent.Create(new { mcp_endpoint = "https://finance.example.test/mcp" })
                    : JsonContent.Create(new List<Currency> { DefaultCurrency.PLN, DefaultCurrency.USD })
            });
        }
    }
}