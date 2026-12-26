using FinanceManager.Api.Features.Identity.Controllers;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public class AuthControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _userName = "refreshuser@example.com";
    private const string _password = "password";
    private const int _userId = 4242;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var user = new User
        {
            UserId = _userId,
            Login = _userName,
            UserRole = UserRole.User,
            CreationDate = DateTime.UtcNow,
        };

        var userRepoMock = new Mock<IUserRepository>();
        userRepoMock.Setup(x => x.GetCredentials(_userName, It.IsAny<CancellationToken>()))
            .ReturnsAsync((user, PasswordHash.Create(_password)));
        userRepoMock.Setup(x => x.GetUser(_userId)).ReturnsAsync(user);
        services.AddSingleton(userRepoMock.Object);

        var activeUsersMock = new Mock<IActiveUsersRepository>();
        activeUsersMock.Setup(x => x.Add(It.IsAny<int>(), It.IsAny<DateOnly>())).Returns(Task.CompletedTask);
        services.AddSingleton(activeUsersMock.Object);

        var refreshTokenServiceMock = new Mock<IRefreshTokenService>();
        refreshTokenServiceMock.Setup(x => x.IssueForPassword(_userId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("refresh-token-1");
        refreshTokenServiceMock.Setup(x => x.ValidateAndRotate("refresh-token-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefreshTokenRotationResult.Rotated(_userId, "refresh-token-2"));
        refreshTokenServiceMock.Setup(x => x.Revoke("refresh-token-2", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        services.AddSingleton(refreshTokenServiceMock.Object);
    }

    [Fact]
    public async Task Login_Refresh_Logout_Flow()
    {
        var ct = TestContext.Current.CancellationToken;

        // Login sets the refresh-token cookie (handled automatically by the client's cookie container).
        var loginRequest = new LoginRequestModel(_userName, _password);
        var loginResponse = await Client.PostAsJsonAsync("api/Login", loginRequest, ct);
        loginResponse.EnsureSuccessStatusCode();
        var setCookie = loginResponse.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join(";", values)
            : string.Empty;
        Assert.Contains("fm_refresh_token", setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/Auth", setCookie, StringComparison.OrdinalIgnoreCase);
        // Secure is intentionally NOT asserted here: the test client talks plain HTTP, and the cookie's Secure flag
        // tracks Request.IsHttps (verified over HTTPS in the AuthController unit tests instead).

        var csrfToken = await BootstrapCsrfToken(ct);

        // Refresh exchanges the cookie plus CSRF header for a new access token without any credentials.
        var refreshResponse = await PostWithCsrf("api/Auth/refresh", csrfToken, ct);
        refreshResponse.EnsureSuccessStatusCode();
        var refreshed = await refreshResponse.Content.ReadFromJsonAsync<LoginResponseModel>(ct);
        Assert.NotNull(refreshed);
        Assert.Equal(_userId, refreshed!.UserId);
        Assert.False(string.IsNullOrWhiteSpace(refreshed.AccessToken));

        // Logout revokes the token server-side and clears the cookie.
        var logoutResponse = await PostWithCsrf("api/Auth/logout", csrfToken, ct);
        logoutResponse.EnsureSuccessStatusCode();

        // After logout there is no usable refresh cookie, so a further refresh is rejected.
        var afterLogout = await PostWithCsrf("api/Auth/refresh", csrfToken, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshAndLogout_WorkWhetherOrNotTheCsrfTokenWasFetchedWithALiveAccessToken(bool fetchedSignedIn)
    {
        var ct = TestContext.Current.CancellationToken;
        (await Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_userName, _password), ct)).EnsureSuccessStatusCode();
        if (fetchedSignedIn) Authorize(_userName, _userId, UserRole.User);
        var csrfToken = await BootstrapCsrfToken(ct);
        if (fetchedSignedIn) ClearAuthorization();
        else Authorize(_userName, _userId, UserRole.User);

        Assert.Equal(HttpStatusCode.OK, (await PostWithCsrf("api/Auth/refresh", csrfToken, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostWithCsrf("api/Auth/logout", csrfToken, ct)).StatusCode);

        ClearAuthorization();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWithCsrf("api/Auth/refresh", csrfToken, ct)).StatusCode);
    }

    [Fact]
    public async Task Login_SetsAScriptReadableSessionPresenceCookieAlongsideTheRefreshToken()
    {
        var ct = TestContext.Current.CancellationToken;

        var loginRequest = new LoginRequestModel(_userName, _password);
        var loginResponse = await Client.PostAsJsonAsync("api/Login", loginRequest, ct);
        loginResponse.EnsureSuccessStatusCode();

        var cookies = loginResponse.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToArray() : [];
        var presenceCookie = cookies.Single(value => value.StartsWith(
            $"{RefreshTokenCookie.PresenceCookieName}=", StringComparison.OrdinalIgnoreCase));

        // Readable by script and site-wide, so the client can check it before deciding to attempt a refresh.
        Assert.DoesNotContain("httponly", presenceCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", presenceCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", presenceCookie, StringComparison.OrdinalIgnoreCase);

        // It is a presence hint, not a credential: the refresh token must never leak into it.
        Assert.DoesNotContain("refresh-token-1", presenceCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Logout_ClearsTheSessionPresenceCookie()
    {
        var ct = TestContext.Current.CancellationToken;

        var loginRequest = new LoginRequestModel(_userName, _password);
        var loginResponse = await Client.PostAsJsonAsync("api/Login", loginRequest, ct);
        loginResponse.EnsureSuccessStatusCode();

        var csrfToken = await BootstrapCsrfToken(ct);
        var logoutResponse = await PostWithCsrf("api/Auth/logout", csrfToken, ct);
        logoutResponse.EnsureSuccessStatusCode();

        var cookies = logoutResponse.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToArray() : [];
        var presenceCookie = cookies.Single(value => value.StartsWith(
            $"{RefreshTokenCookie.PresenceCookieName}=", StringComparison.OrdinalIgnoreCase));

        // An expiry in the past is how deletion is expressed; without it the client would keep believing a
        // session is restorable and go on paying for a refresh that can only fail.
        Assert.Contains("expires=Thu, 01 Jan 1970", presenceCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Refresh_WithoutCsrfToken_ReturnsForbidden()
    {
        var ct = TestContext.Current.CancellationToken;
        var loginRequest = new LoginRequestModel(_userName, _password);
        var loginResponse = await Client.PostAsJsonAsync("api/Login", loginRequest, ct);
        loginResponse.EnsureSuccessStatusCode();

        var response = await Client.PostAsync("api/Auth/refresh", content: null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Refresh_WithValidCsrfButWithoutCookie_ReturnsUnauthorized()
    {
        var ct = TestContext.Current.CancellationToken;
        var csrfToken = await BootstrapCsrfToken(ct);

        var response = await PostWithCsrf("api/Auth/refresh", csrfToken, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CsrfToken_SetsReadableRequestTokenAndFrameworkCookie()
    {
        var response = await Client.GetAsync("api/Auth/csrf-token", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.ToArray()
            : [];
        var requestTokenCookie = cookies.Single(value => value.StartsWith(
            $"{AuthController.CsrfTokenCookieName}=", StringComparison.OrdinalIgnoreCase));

        var antiforgeryCookie = Assert.Single(cookies, value =>
            value.StartsWith("fm_antiforgery=", StringComparison.Ordinal));
        Assert.Contains("samesite=lax", antiforgeryCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", antiforgeryCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", requestTokenCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("httponly", requestTokenCookie, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> BootstrapCsrfToken(CancellationToken cancellationToken)
    {
        var response = await Client.GetAsync("api/Auth/csrf-token", cancellationToken);
        response.EnsureSuccessStatusCode();

        var setCookie = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values
            : throw new InvalidOperationException("CSRF endpoint did not return cookies.");

        var csrfCookie = setCookie.Single(value => value.StartsWith(
            $"{AuthController.CsrfTokenCookieName}=", StringComparison.OrdinalIgnoreCase));
        return WebUtility.UrlDecode(csrfCookie.Split(';', 2)[0]
            .Substring(AuthController.CsrfTokenCookieName.Length + 1));
    }

    private Task<HttpResponseMessage> PostWithCsrf(string requestUri, string csrfToken, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        request.Headers.TryAddWithoutValidation(IAntiforgeryTokenService.HeaderName, csrfToken);
        return Client.SendAsync(request, cancellationToken);
    }
}