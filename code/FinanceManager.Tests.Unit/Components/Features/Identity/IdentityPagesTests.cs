using Blazored.LocalStorage;
using Bunit;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Mcp.Components;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;

namespace FinanceManager.Tests.Unit.Components.Features.Identity;

[Trait("Category", "Unit")]
public sealed class IdentityPagesTests : BunitContext
{
    private const string _email = "example@example.invalid";
    private const string _password = "example-password";
    private readonly Mock<ILoginService> _login = new();
    private readonly Mock<IUserService> _users = new();

    public IdentityPagesTests()
    {
        Services.AddMudServices();
        Services.AddLogging();
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton(_login.Object);
        Services.AddSingleton(_users.Object);
        var storage = new Mock<ILocalStorageService>();
        storage.Setup(service => service.ContainKeyAsync("isThisFirstVisit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        Services.AddSingleton(storage.Object);
    }

    [Theory]
    [InlineData("invalid", "Incorrect username or password.")]
    [InlineData("locked", "This account is temporarily locked due to repeated failed login attempts. Please try again later.")]
    [InlineData("limited", "Too many attempts. Please try again in 2 seconds.")]
    public async Task LoginFailure_ShowsTheExistingErrorAndRequestsFocus(string status, string message)
    {
        var result = status switch
        {
            "locked" => LoginResult.LockedOut(),
            "limited" => LoginResult.RateLimited(TimeSpan.FromSeconds(2)),
            _ => LoginResult.InvalidCredentials(),
        };
        _login.Setup(service => service.Login(_email, _password)).ReturnsAsync(result);
        var form = SetUpForm(new() { ["username"] = _email, ["password"] = _password });
        var page = Render<LoginComponent>();

        Assert.Equal("username", page.Find("#login-email").GetAttribute("autocomplete"));
        Assert.Equal("current-password", page.Find("#login-password").GetAttribute("autocomplete"));
        Assert.NotEmpty(page.FindAll("[data-testid=login-demo]"));

        await page.Find("form").SubmitAsync();

        Assert.Equal(message, page.Find("#login-error").TextContent.Trim());
        Assert.Single(form.Invocations["focusError"]);
    }

    [Fact]
    public async Task AppSignIn_ShowsReadAccessAndContinuesViaTheExistingBridge()
    {
        const string returnUrl = "https://example.invalid/connect/authorize";
        _login.SetupSequence(service => service.GetLoggedUser())
            .ReturnsAsync((UserSession?)null)
            .ReturnsAsync(new UserSession { UserName = _email, Password = "", UserRole = UserRole.User, Token = "test-token" });
        _login.Setup(service => service.Login(_email, _password)).ReturnsAsync(LoginResult.Success());
        SetUpForm(new() { ["username"] = _email, ["password"] = _password });
        var bridge = JSInterop.SetupVoid("financeManager.postOAuthBridge", "test-token", returnUrl);
        bridge.SetVoidResult();
        var page = Render<LoginComponent>(parameters => parameters.Add(component => component.ReturnUrl, returnUrl));

        Assert.Contains("Cash, bond and investment transactions", page.Markup);
        Assert.Empty(page.FindAll("[data-testid=login-demo]"));
        Assert.Single(page.FindAll("[data-testid=login-register]"));

        await page.Find("form").SubmitAsync();

        Assert.Single(bridge.Invocations);
    }

    [Fact]
    public async Task RegistrationMismatch_ShowsAnErrorOnTheConfirmationFieldWithoutCallingTheApi()
    {
        var form = SetUpForm(RegistrationFields("different-password"));
        var page = Render<RegisterComponent>();

        await page.Find("form").SubmitAsync();

        _users.Verify(service => service.AddUser(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PricingLevel>(),
            It.IsAny<string?>(), It.IsAny<string?>()), Times.Never);
        Assert.Equal("true", page.Find("#register-confirm").GetAttribute("aria-invalid"));
        Assert.Equal("Passwords don't match", page.Find("#register-error").TextContent.Trim());
        Assert.Single(form.Invocations["focusError"]);
    }

    [Fact]
    public async Task RegistrationFailure_ReplacesBothPasswordFieldsAndKeepsTheGenericError()
    {
        _users.Setup(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", "")).ReturnsAsync(false);
        SetUpForm(RegistrationFields(_password));
        var page = Render<RegisterComponent>();
        var originalField = page.FindComponent<AuthPasswordField>().Instance;

        await page.Find("form").SubmitAsync();

        _users.Verify(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", ""), Times.Once);
        Assert.NotSame(originalField, page.FindComponent<AuthPasswordField>().Instance);
        Assert.Equal("Incorrect username or password.", page.Find("#register-error").TextContent.Trim());
    }

    [Fact]
    public void Connect_KeepsTheAccessListWhenDiscoveryFails()
    {
        var discovery = new TaskCompletionSource<HttpResponseMessage>();
        Services.AddSingleton(new HttpClient(new DiscoveryHandler(discovery.Task)) { BaseAddress = new Uri("https://example.invalid") });
        var page = Render<McpConnectPage>();
        Assert.Contains("Loading connection details", page.Markup);
        Assert.Contains("Cash, bond and investment transactions", page.Markup);

        discovery.SetResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        page.WaitForElement("[data-testid=mcp-discovery-error]");
        Assert.Contains("Cash, bond and investment transactions", page.Markup);
        Assert.Empty(page.FindAll("[data-testid=mcp-server-url]"));
    }

    private BunitJSModuleInterop SetUpForm(Dictionary<string, string> fields)
    {
        var form = JSInterop.SetupModule("./_content/FinanceManager.Components/Features/Identity/Components/AuthForm.razor.js");
        form.Setup<Dictionary<string, string>>("readFields", _ => true).SetResult(fields);
        form.SetupVoid("focusError", _ => true).SetVoidResult();
        return form;
    }

    private static Dictionary<string, string> RegistrationFields(string confirmation) => new()
    {
        ["username"] = _email,
        ["password"] = _password,
        ["confirmation"] = confirmation,
        ["given-name"] = "Example",
        ["family-name"] = "",
    };

    private sealed class DiscoveryHandler(Task<HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => response;
    }
}