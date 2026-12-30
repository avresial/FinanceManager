using Blazored.LocalStorage;
using Bunit;
using FinanceManager.Components.Features.Identity.Components;
using FinanceManager.Components.Features.Identity.HttpClients;
using FinanceManager.Components.Features.Mcp.Components;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using System.Net;
using System.Text;

namespace FinanceManager.Tests.Unit.Components.Features.Identity;

[Trait("Category", "Unit")]
public sealed class IdentityPagesTests : BunitContext
{
    private const string _email = "example@example.invalid";
    private const string _password = "example-password";
    private readonly Mock<ILoginService> _login = new();
    private readonly Mock<IUserService> _users = new();
    private const string _resetLinkModulePath =
        "./_content/FinanceManager.Components/Features/Identity/Components/ResetPasswordComponent.razor.js";
    private StubHandler? _lastHandler;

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
        // Sign-in asks for availability on every render; the default answer keeps the forgot link hidden.
        AddPasswordReset(HttpStatusCode.NotFound, "{}");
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
    public async Task SignInForm_RefusedDemo_SaysSoInsteadOfBlamingThePassword()
    {
        _login.Setup(service => service.Login("guest", _password))
            .ReturnsAsync(LoginResult.DemoUnavailable(TimeSpan.FromMinutes(7)));
        SetUpForm(new() { ["username"] = "guest", ["password"] = _password });
        var page = Render<LoginComponent>();

        await page.Find("form").SubmitAsync();

        Assert.Equal("The demo is busy right now. Please try again in about 7 minutes.",
            page.Find("#login-error").TextContent.Trim());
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
        Assert.Equal("Passwords don't match", page.Find("#register-confirm-note").TextContent.Trim());
        Assert.Equal("register-confirm-note", page.Find("#register-confirm").GetAttribute("aria-describedby"));
        Assert.Empty(page.Find("#register-error").TextContent.Trim());
        Assert.Single(form.Invocations["focusError"]);
    }

    [Fact]
    public async Task Login_WithEmptyFields_NamesThemWithoutCallingTheApi()
    {
        var form = SetUpForm(new() { ["username"] = "", ["password"] = "" });
        var page = Render<LoginComponent>();

        await page.Find("form").SubmitAsync();

        _login.Verify(service => service.Login(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Equal("Enter your email", page.Find("#login-email-note").TextContent.Trim());
        Assert.Equal("Enter your password", page.Find("#login-password-note").TextContent.Trim());
        Assert.Single(form.Invocations["focusError"]);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public async Task Registration_AcceptsTheSamePasswordLengthsAsTheApi(int length, bool accepted)
    {
        var password = new string('p', length);
        _users.Setup(service => service.AddUser(_email, password, PricingLevel.Free, "Example", "")).ReturnsAsync(AddUserResult.Failed());
        var fields = RegistrationFields(password);
        fields["password"] = password;
        SetUpForm(fields);
        var page = Render<RegisterComponent>();
        Assert.Equal("At least 12 characters", page.Find("#register-password-note").TextContent.Trim());

        await page.Find("form").SubmitAsync();

        _users.Verify(service => service.AddUser(_email, password, PricingLevel.Free, "Example", ""), accepted ? Times.Once : Times.Never);
        Assert.Equal(accepted ? "At least 12 characters" : "Use 12 to 128 characters", page.Find("#register-password-note").TextContent.Trim());
    }

    [Fact]
    public async Task Registration_RefusesSpacesOnlyWithoutCallingTheApi()
    {
        var password = new string(' ', 12);
        var fields = RegistrationFields(password);
        fields["password"] = password;
        SetUpForm(fields);
        var page = Render<RegisterComponent>();

        await page.Find("form").SubmitAsync();

        _users.Verify(service => service.AddUser(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PricingLevel>(),
            It.IsAny<string?>(), It.IsAny<string?>()), Times.Never);
        Assert.Equal("Use 12 to 128 characters", page.Find("#register-password-note").TextContent.Trim());
    }

    [Theory]
    [InlineData(8)]
    [InlineData(21)]
    [InlineData(128)]
    public async Task Login_SendsOlderAndLongPasswordsUnchanged(int length)
    {
        var password = new string('p', length);
        _login.Setup(service => service.Login(_email, password)).ReturnsAsync(LoginResult.InvalidCredentials());
        SetUpForm(new() { ["username"] = _email, ["password"] = password });
        var page = Render<LoginComponent>();
        Assert.False(page.Find("#login-password").HasAttribute("maxlength"));

        await page.Find("form").SubmitAsync();

        _login.Verify(service => service.Login(_email, password), Times.Once);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    public async Task ResetPassword_AsksForTwelveCharacters(int length, bool accepted)
    {
        var password = new string('p', length);
        AddPasswordReset(HttpStatusCode.OK, "{}");
        SetUpForm(new() { ["password"] = password, ["confirmation"] = password });
        SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");
        Assert.Equal("At least 12 characters", page.Find("#reset-password-note").TextContent.Trim());

        await page.Find("form").SubmitAsync();

        Assert.Equal(accepted, page.FindAll("[data-testid=reset-success]").Count == 1);
    }

    [Theory]
    [InlineData(UserRole.User, "")]
    [InlineData(UserRole.Admin, "Admin/Dashboard")]
    public async Task Login_OpensTheStartPageOfTheRole(UserRole role, string target)
    {
        _login.SetupSequence(service => service.GetLoggedUser())
            .ReturnsAsync((UserSession?)null)
            .ReturnsAsync(new UserSession { UserName = _email, Password = "", UserRole = role, Token = "test-token" });
        _login.Setup(service => service.Login(_email, _password)).ReturnsAsync(LoginResult.Success());
        SetUpForm(new() { ["username"] = _email, ["password"] = _password });
        var page = Render<LoginComponent>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("login");

        await page.Find("form").SubmitAsync();

        Assert.Equal(navigation.BaseUri + target, navigation.Uri);
    }

    [Fact]
    public async Task Demo_SignsInAsGuestOnce()
    {
        var signIn = new TaskCompletionSource<LoginResult>();
        _login.Setup(service => service.Login("Guest", It.IsAny<string>())).Returns(signIn.Task);
        SetUpForm([]);
        var page = Render<LoginComponent>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("login");

        var first = page.Find("[data-testid=login-demo]").ClickAsync();
        Assert.Equal("Opening the demo…", page.Find("[data-testid=login-demo]").TextContent.Trim());
        await page.Find("[data-testid=login-demo]").ClickAsync();
        signIn.SetResult(LoginResult.Success());
        await first;

        _login.Verify(service => service.Login("Guest", It.IsAny<string>()), Times.Once);
        Assert.Equal(navigation.BaseUri, navigation.Uri);
    }

    [Theory]
    [InlineData(720, "in about 12 minutes")]
    [InlineData(60, "in about 1 minute")]
    [InlineData(10, "in less than a minute")]
    public async Task Demo_WhenRefused_SaysWhenToTryAgainAndStaysOnThePage(int seconds, string when)
    {
        _login.Setup(service => service.Login("Guest", It.IsAny<string>()))
            .ReturnsAsync(LoginResult.DemoUnavailable(TimeSpan.FromSeconds(seconds)));
        SetUpForm([]);
        var page = Render<LoginComponent>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("login");

        await page.Find("[data-testid=login-demo]").ClickAsync();

        Assert.Equal($"The demo is busy right now. Please try again {when}.", page.Find("[data-testid=login-demo-error]").TextContent.Trim());
        Assert.Equal(navigation.BaseUri + "login", navigation.Uri);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registration_SignsInOrConfirmsTheNewAccount(bool signedIn)
    {
        _users.Setup(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", "")).ReturnsAsync(AddUserResult.Created());
        _login.Setup(service => service.Login(_email, _password))
            .ReturnsAsync(signedIn ? LoginResult.Success() : LoginResult.InvalidCredentials());
        SetUpForm(RegistrationFields(_password));
        var page = Render<RegisterComponent>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("register");

        await page.Find("form").SubmitAsync();

        Assert.Equal(navigation.BaseUri + (signedIn ? "" : "register"), navigation.Uri);
        Assert.Equal(signedIn ? 0 : 1, page.FindAll("[data-testid=register-done]").Count);
    }

    [Fact]
    public async Task ResetPassword_WhenAccepted_MovesFocusToTheConfirmation()
    {
        AddPasswordReset(HttpStatusCode.OK, "{}");
        SetUpForm(new() { ["password"] = _password, ["confirmation"] = _password });
        SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");

        await page.Find("form").SubmitAsync();

        Assert.NotEmpty(page.FindAll("[data-testid=reset-success]"));
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public async Task ForgotPassword_ShowsTheApiMessage()
    {
        AddPasswordReset(HttpStatusCode.OK, """{"message":"Example reply"}""");
        SetUpForm(new() { ["username"] = _email });
        var page = Render<ForgotPasswordComponent>();

        await page.Find("form").SubmitAsync();

        Assert.Equal("Example reply", page.Find("[data-testid=forgot-sent]").TextContent.Trim());
        JSInterop.VerifyFocusAsyncInvoke();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "true", true)]
    [InlineData(HttpStatusCode.OK, "false", false)]
    [InlineData(HttpStatusCode.OK, "\"true\"", false)]
    [InlineData(HttpStatusCode.NotFound, "{}", false)]
    [InlineData(HttpStatusCode.InternalServerError, "true", false)]
    public void SignIn_OffersForgotPasswordOnlyWhenTheServerSaysItIsAvailable(HttpStatusCode status, string json, bool offered)
    {
        AddPasswordReset(status, json);
        SetUpForm([]);
        var page = Render<LoginComponent>();

        if (offered) page.WaitForElement("[data-testid=login-forgot-password]");

        Assert.Equal(offered ? 1 : 0, page.FindAll("[data-testid=login-forgot-password]").Count);
    }

    [Fact]
    public async Task ResetPassword_SendsTheFragmentTokenInTheBodyAndReadsItOnce()
    {
        AddPasswordReset(HttpStatusCode.OK, "{}");
        SetUpForm(new() { ["password"] = _password, ["confirmation"] = _password });
        var link = SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");

        await page.Find("form").SubmitAsync();

        var request = _lastHandler!.Requests.Single();
        Assert.Contains("example-token", request.Body);
        Assert.DoesNotContain("example-token", request.Uri!.ToString());
        Assert.Single(link.Invocations["takeTokenFromFragment"]);
    }

    [Fact]
    public void ResetPassword_WithoutATokenInTheLink_OffersANewLinkAndNoForm()
    {
        SetUpResetLink(null);
        var page = Render<ResetPasswordComponent>();

        page.WaitForElement("[data-testid=reset-missing-token]");

        Assert.Empty(page.FindAll("form"));
        Assert.Equal("forgot-password", page.Find("[data-testid=reset-request-new]").GetAttribute("href"));
    }

    [Fact]
    public async Task ResetPassword_WhenTheLinkIsExpiredOrUsed_ShowsARequestForANewLink()
    {
        AddPasswordReset(HttpStatusCode.BadRequest, "{}");
        SetUpForm(new() { ["password"] = _password, ["confirmation"] = _password });
        SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");

        await page.Find("form").SubmitAsync();

        Assert.Equal("This password reset link is invalid or has expired. Please request a new one.",
            page.Find("[data-testid=reset-expired]").TextContent.Trim());
        Assert.Empty(page.FindAll("form"));
        Assert.Equal("forgot-password", page.Find("[data-testid=reset-request-new]").GetAttribute("href"));
    }

    [Fact]
    public async Task ResetPassword_WhenTheServerFails_KeepsTheFormWithAGenericError()
    {
        AddPasswordReset(HttpStatusCode.InternalServerError, "{}");
        SetUpForm(new() { ["password"] = _password, ["confirmation"] = _password });
        SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");

        await page.Find("form").SubmitAsync();

        Assert.Equal("Something went wrong. Please try again.", page.Find("#reset-error").TextContent.Trim());
        Assert.Single(page.FindAll("form"));
        Assert.Empty(page.FindAll("[data-testid=reset-expired]"));
    }

    [Fact]
    public async Task ResetPassword_WhenTheRequestTimesOut_KeepsTheFormWithAGenericError()
    {
        AddPasswordReset(Task.FromException<HttpResponseMessage>(new TaskCanceledException()));
        SetUpForm(new() { ["password"] = _password, ["confirmation"] = _password });
        SetUpResetLink("example-token");
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("form");

        await page.Find("form").SubmitAsync();

        Assert.Equal("Something went wrong. Please try again.", page.Find("#reset-error").TextContent.Trim());
    }

    [Fact]
    public async Task AvailabilityCheck_ThatTimesOut_CountsAsUnavailable()
    {
        AddPasswordReset(Task.FromException<HttpResponseMessage>(new TaskCanceledException()));

        Assert.False(await Services.GetRequiredService<PasswordResetHttpClient>()
            .IsForgotPasswordAvailable(Xunit.TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ResetPassword_ReadsALinkPastedIntoTheOpenPage()
    {
        SetUpForm([]);
        var link = JSInterop.SetupModule(_resetLinkModulePath);
        var take = link.Setup<string?>("takeTokenFromFragment", _ => true);
        take.SetResult(null);
        var page = Render<ResetPasswordComponent>();
        page.WaitForElement("[data-testid=reset-missing-token]");

        take.SetResult("example-token");
        Services.GetRequiredService<NavigationManager>().NavigateTo("reset-password#token=example-token");

        page.WaitForElement("form");
        Assert.Empty(page.FindAll("[data-testid=reset-missing-token]"));
    }

    [Fact]
    public async Task RegistrationFailure_ReplacesBothPasswordFieldsAndSaysToTryAgain()
    {
        _users.Setup(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", "")).ReturnsAsync(AddUserResult.Failed());
        SetUpForm(RegistrationFields(_password));
        var page = Render<RegisterComponent>();
        var originalField = PasswordField(page);

        await page.Find("form").SubmitAsync();

        _users.Verify(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", ""), Times.Once);
        Assert.NotSame(originalField, PasswordField(page));
        Assert.Equal("Your account could not be created. Please try again.", page.Find("#register-error").TextContent.Trim());
    }

    [Theory]
    [InlineData(30, "Too many attempts. Please try again in 30 seconds.")]
    [InlineData(0, "Too many attempts. Please wait a moment and try again.")]
    public async Task RegistrationRateLimited_SaysWhenToTryAgain(int seconds, string message)
    {
        _users.Setup(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", ""))
            .ReturnsAsync(AddUserResult.RateLimited(TimeSpan.FromSeconds(seconds)));
        SetUpForm(RegistrationFields(_password));
        var page = Render<RegisterComponent>();

        await page.Find("form").SubmitAsync();

        Assert.Equal(message, page.Find("#register-error").TextContent.Trim());
    }

    [Theory]
    [InlineData("Email refused.", null)]
    [InlineData(null, "Password refused.")]
    public async Task RegistrationRefused_ShowsTheReasonAtTheFieldAndFocusesIt(string? emailError, string? passwordError)
    {
        _users.Setup(service => service.AddUser(_email, _password, PricingLevel.Free, "Example", ""))
            .ReturnsAsync(AddUserResult.Refused(emailError, passwordError));
        var form = SetUpForm(RegistrationFields(_password));
        var page = Render<RegisterComponent>();
        var (refused, other) = emailError is null ? ("register-password", "register-email") : ("register-email", "register-password");

        await page.Find("form").SubmitAsync();

        Assert.Equal(emailError ?? passwordError, page.Find($"#{refused}-note").TextContent.Trim());
        Assert.Equal("true", page.Find($"#{refused}").GetAttribute("aria-invalid"));
        Assert.False(page.Find($"#{other}").HasAttribute("aria-invalid"));
        Assert.Empty(page.Find("#register-error").TextContent.Trim());
        Assert.Single(form.Invocations["focusError"]);
    }

    [Fact]
    public void Connect_KeepsTheAccessListWhenDiscoveryFails()
    {
        var discovery = new TaskCompletionSource<HttpResponseMessage>();
        Services.AddSingleton(new HttpClient(new StubHandler(discovery.Task)) { BaseAddress = new Uri("https://example.invalid") });
        var page = Render<McpConnectPage>();
        Assert.Contains("Loading connection details", page.Markup);
        Assert.Contains("Cash, bond and investment transactions", page.Markup);

        discovery.SetResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        page.WaitForElement("[data-testid=mcp-discovery-error]");
        Assert.Contains("Cash, bond and investment transactions", page.Markup);
        Assert.Empty(page.FindAll("[data-testid=mcp-server-url]"));
    }

    private static AuthField PasswordField(IRenderedComponent<RegisterComponent> page) =>
        page.FindComponents<AuthField>().Single(field => field.Instance.Id == "register-password").Instance;

    private void AddPasswordReset(HttpStatusCode status, string json) =>
        AddPasswordReset(Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }));

    private void AddPasswordReset(Task<HttpResponseMessage> response)
    {
        _lastHandler = new StubHandler(response);
        Services.AddSingleton(new PasswordResetHttpClient(
            new HttpClient(_lastHandler) { BaseAddress = new Uri("https://example.invalid") }));
    }

    private BunitJSModuleInterop SetUpResetLink(string? token)
    {
        var link = JSInterop.SetupModule(_resetLinkModulePath);
        link.Setup<string?>("takeTokenFromFragment", _ => true).SetResult(token);
        return link;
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

    private sealed class StubHandler(Task<HttpResponseMessage> response) : HttpMessageHandler
    {
        public List<(Uri? Uri, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri, body));
            return await response;
        }
    }
}