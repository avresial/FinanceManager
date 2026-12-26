using FinanceManager.Api.Features.Identity.Controllers;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.EntityFrameworkCore.Models;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Xunit;
using static FinanceManager.Tests.Integration.Features.Mcp.McpOAuthConsentTestForm;

namespace FinanceManager.Tests.Integration.Features.Mcp.Controllers;

/// <summary>
/// Connecting an app around a password change, over HTTP with the real account storage. The steps follow each other within
/// milliseconds, so they also cover sessions from before and after the change that share the same second.
/// </summary>
[Collection("api")]
[Trait("Category", "Integration")]
public sealed class McpPasswordChangeTests : IDisposable
{
    private const int _userId = 7463;
    private const string _login = "mcp-change@example.test";
    private const string _oldPassword = "original-password";
    private const string _newPassword = "changed-password";
    private static readonly string _authorizationUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
    {
        ["client_id"] = "finance-manager-mcp-test-no-pkce",
        ["response_type"] = "code",
        ["redirect_uri"] = "http://127.0.0.1:6274/oauth/no-pkce-callback",
        ["scope"] = "mcp offline_access",
        ["resource"] = "http://localhost/mcp",
        ["state"] = "test-state"
    });

    private readonly FinanceManagerApiTestApp _app = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PasswordChange_RefusesOlderSessions_AndLetsThisBrowserConnect()
    {
        await Seed();
        using var otherDevice = CreateBrowser();
        var otherToken = await SignIn(otherDevice, _oldPassword);
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(otherDevice, otherToken)).StatusCode);
        var openConsent = await ReadConsentForm(otherDevice, _authorizationUrl, Ct);
        using var idleDevice = CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(idleDevice, otherToken)).StatusCode);
        using var browser = CreateBrowser();
        var earlierToken = await SignIn(browser, _oldPassword);

        browser.DefaultRequestHeaders.Authorization = new("Bearer", earlierToken);
        var change = await ChangePassword(browser, _newPassword, _oldPassword);
        change.EnsureSuccessStatusCode();
        browser.DefaultRequestHeaders.Authorization = null;

        await AssertCannotConnect(otherDevice, idleDevice, otherToken, openConsent);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bridge(browser, earlierToken)).StatusCode);
        await AssertConnects(browser, await Refresh(browser));
    }

    [Fact]
    public async Task PasswordReset_RefusesOlderSessions_AndLetsANewSignInConnect()
    {
        await Seed();
        using var otherDevice = CreateBrowser();
        var otherToken = await SignIn(otherDevice, _oldPassword);
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(otherDevice, otherToken)).StatusCode);
        var openConsent = await ReadConsentForm(otherDevice, _authorizationUrl, Ct);
        using var idleDevice = CreateBrowser();
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(idleDevice, otherToken)).StatusCode);

        using (var scope = _app.Services.CreateScope())
        {
            var now = DateTime.UtcNow;
            var passwords = scope.ServiceProvider.GetRequiredService<IPasswordResetTokenRepository>();
            var link = new PasswordResetToken { UserId = _userId, TokenHash = "invented-hash", CreatedAt = now, ExpiresAt = now.AddMinutes(30) };
            Assert.True(await passwords.TryIssue(link, now.AddHours(-1), 3, Ct));
            Assert.True(await passwords.TryReset("invented-hash", PasswordEncryptionProvider.EncryptPassword(_newPassword), now, Ct));
        }

        await AssertCannotConnect(otherDevice, idleDevice, otherToken, openConsent);
        using var browser = CreateBrowser();
        await AssertConnects(browser, await SignIn(browser, _newPassword));
    }

    [Fact]
    public async Task OlderAdministratorSession_CannotRenewItselfWithAnotherPasswordChange()
    {
        await Seed(UserRole.Admin);
        using var otherDevice = CreateBrowser();
        var otherToken = await SignIn(otherDevice, _oldPassword);
        using var browser = CreateBrowser();
        browser.DefaultRequestHeaders.Authorization = new("Bearer", await SignIn(browser, _oldPassword));
        (await ChangePassword(browser, _newPassword)).EnsureSuccessStatusCode();

        otherDevice.DefaultRequestHeaders.Authorization = new("Bearer", otherToken);
        var refused = await ChangePassword(otherDevice, "stolen-session-password");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        // The browser that made the change refreshes and can go on.
        browser.DefaultRequestHeaders.Authorization = new("Bearer", await Refresh(browser));
        (await ChangePassword(browser, "third-long-password")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TokenWithoutItsExactIssueTime_CannotConnect()
    {
        await Seed();
        using var browser = CreateBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Bridge(browser, WriteToken())).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(browser, WriteToken(SessionIssuedAt.ToClaim(DateTime.UtcNow)))).StatusCode);
    }

    public void Dispose() => _app.Dispose();

    private static async Task AssertCannotConnect(
        HttpClient browser, HttpClient idleBrowser, string token, Dictionary<string, string> openConsent)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SubmitDecision(browser, openConsent, "allow", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bridge(browser, token)).StatusCode);
        var authorize = await idleBrowser.GetAsync(_authorizationUrl, Ct);
        Assert.StartsWith("http://localhost/login?returnUrl=", authorize.Headers.Location!.AbsoluteUri);
    }

    private async Task AssertConnects(HttpClient browser, string token)
    {
        Assert.Equal(HttpStatusCode.Redirect, (await Bridge(browser, token)).StatusCode);
        var allowed = await SubmitDecision(browser, await ReadConsentForm(browser, _authorizationUrl, Ct), "allow", Ct);
        Assert.True(QueryHelpers.ParseQuery(allowed.Headers.Location!.Query).ContainsKey("code"));

        using var scope = _app.Services.CreateScope();
        Assert.Single(scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<OpenIddictEntityFrameworkCoreAuthorization>());
    }

    private string WriteToken(params Claim[] claims)
    {
        var options = _app.Services.GetRequiredService<IOptions<JwtAuthOptions>>().Value;
        JwtSecurityTokenHandler handler = new();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new([new Claim(ClaimTypes.NameIdentifier, _userId.ToString()), .. claims]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            Issuer = options.Issuer,
            Audience = options.Audience,
            SigningCredentials = new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key)), SecurityAlgorithms.HmacSha512Signature)
        }));
    }

    private static Task<HttpResponseMessage> ChangePassword(HttpClient browser, string password, string? current = null) =>
        browser.PutAsJsonAsync("api/User/UpdatePassword", new UpdatePassword(_userId, password, current), Ct);

    private async Task Seed(UserRole role = UserRole.User)
    {
        using var scope = _app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await database.Database.EnsureCreatedAsync(Ct);
        database.Users.Add(new UserDto
        {
            Id = _userId,
            Login = _login,
            Password = PasswordEncryptionProvider.EncryptPassword(_oldPassword),
            UserRole = role,
            CreationDate = DateTime.UtcNow
        });
        await database.SaveChangesAsync(Ct);
        await scope.ServiceProvider.GetRequiredService<McpOAuthConfigurationReconciler>()
            .ReconcileAsync(scope.ServiceProvider.GetRequiredService<IOptions<McpOAuthOptions>>().Value, Ct);
    }

    private HttpClient CreateBrowser() => _app.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://localhost/")
    });

    private static async Task<string> SignIn(HttpClient browser, string password) =>
        await AccessToken(await browser.PostAsJsonAsync("api/Login", new LoginRequestModel(_login, password), Ct));

    private static async Task<string> Refresh(HttpClient browser)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "api/Auth/refresh");
        request.Headers.Add("X-CSRF-Token", await CsrfToken(browser));
        return await AccessToken(await browser.SendAsync(request, Ct));
    }

    private static async Task<string> AccessToken(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponseModel>(Ct))!.AccessToken!;
    }

    private static async Task<HttpResponseMessage> Bridge(HttpClient browser, string token) =>
        await browser.PostAsync("api/Auth/oauth-bridge", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = token,
            ["returnUrl"] = "http://localhost" + _authorizationUrl,
            ["__RequestVerificationToken"] = await CsrfToken(browser)
        }), Ct);

    private static async Task<string> CsrfToken(HttpClient browser)
    {
        var response = await browser.GetAsync("api/Auth/csrf-token", Ct);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith($"{AuthController.CsrfTokenCookieName}=", StringComparison.Ordinal));
        return WebUtility.UrlDecode(cookie.Split(';')[0].Split('=', 2)[1]);
    }
}