using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public class LoginControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    // Stored login is lowercased (logins are normalized at the API boundary); see the mixed-case test below.
    private static readonly string _testUserName = "testuser@example.com";
    private static readonly string _testPassword = "password";
    private static readonly string _testPasswordHash = PasswordHash.Create(_testPassword);
    private TestDatabase? _testDatabase;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        _testDatabase = new TestDatabase();
        services.AddSingleton(_testDatabase.Context);

        var userRepoMock = new Mock<IUserRepository>();
        userRepoMock.Setup(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new User
            {
                UserId = 99,
                Login = _testUserName,
                UserRole = UserRole.User,
                CreationDate = DateTime.UtcNow
            }, _testPasswordHash));

        services.AddSingleton(userRepoMock.Object);
        var refresh = new Mock<IRefreshTokenService>();
        refresh.Setup(x => x.IssueForPassword(99, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("invented-refresh-token");
        services.AddSingleton(refresh.Object);

        Mock<IActiveUsersRepository> activeUsersMock = new();
        activeUsersMock.Setup(x => x.Add(It.IsAny<int>(), It.IsAny<DateOnly>())).Returns(Task.CompletedTask);
        services.AddSingleton(activeUsersMock.Object);
    }

    [Fact]
    public async Task Login_ReturnsToken_ForValidCredentials()
    {
        // arrange
        // The API loads the stored hash before verifying the password.
        LoginRequestModel request = new(_testUserName, _testPassword);

        // act
        var response = await Client.PostAsJsonAsync("api/Login", request, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LoginResponseModel>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(body);
        Assert.Equal(_testUserName, body.UserName);
        Assert.Equal(99, body.UserId);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
    }

    [Fact]
    public async Task Login_ReturnsToken_ForMixedCaseCredentials()
    {
        // arrange: post the username with different casing than the stored (lowercased) login. The API normalizes
        // the username before lookup, so this must still authenticate.
        LoginRequestModel request = new("TestUser@Example.com", _testPassword);

        // act
        var response = await Client.PostAsJsonAsync("api/Login", request, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LoginResponseModel>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(body);
        Assert.Equal(_testUserName, body.UserName);
        Assert.Equal(99, body.UserId);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(21)]
    [InlineData(128)]
    public async Task Login_AcceptsOlderAndLongPasswords(int length)
    {
        var password = new string('p', length);
        using var app = new FinanceManagerApiTestApp(services =>
        {
            ConfigureServices(services);
            var users = new Mock<IUserRepository>();
            users.Setup(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>()))
                .ReturnsAsync((new User { UserId = 99, Login = _testUserName, UserRole = UserRole.User, CreationDate = DateTime.UtcNow }, PasswordHash.Create(password)));
            services.AddSingleton(users.Object);
        });

        var response = await app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_testUserName, password),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task LoginSucceedsWhenLegacyHashUpgradeCannotBeSaved()
    {
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(_testPassword)));
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>()))
            .ReturnsAsync((new User { UserId = 99, Login = _testUserName, CreationDate = DateTime.UtcNow }, legacyHash));
        users.Setup(x => x.TryUpgradePasswordHash(99, legacyHash, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Simulated write failure"));

        using var app = new FinanceManagerApiTestApp(services =>
        {
            ConfigureServices(services);
            services.AddSingleton(users.Object);
        });

        using var response = await app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_testUserName, _testPassword),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        users.Verify(x => x.TryUpgradePasswordHash(99, legacyHash, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task LoginRechecksThePasswordWhenTheStoredHashChanges(bool samePassword, HttpStatusCode expectedStatus)
    {
        var user = new User { UserId = 99, Login = _testUserName, CreationDate = DateTime.UtcNow };
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(_testPassword)));
        var latestHash = samePassword ? _testPasswordHash : PasswordHash.Create("different-password");
        var users = new Mock<IUserRepository>();
        users.SetupSequence(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>()))
            .ReturnsAsync((user, legacyHash))
            .ReturnsAsync((user, latestHash));

        var refresh = new Mock<IRefreshTokenService>();
        var attempts = 0;
        refresh.Setup(x => x.IssueForPassword(user.UserId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, string hash, CancellationToken _) =>
            {
                attempts++;
                Assert.True(hash == (attempts == 1 ? legacyHash : latestHash));
                return attempts == 1 ? null : "invented-refresh-token";
            });

        using var app = new FinanceManagerApiTestApp(services =>
        {
            ConfigureServices(services);
            services.AddSingleton(users.Object);
            services.AddSingleton(refresh.Object);
        });

        using var response = await app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_testUserName, _testPassword),
            TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(samePassword ? 2 : 1, attempts);
        users.Verify(x => x.TryUpgradePasswordHash(user.UserId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LoginReturnsNoTokenWhenTheSessionCannotBeStored()
    {
        var user = new User { UserId = 99, Login = _testUserName, CreationDate = DateTime.UtcNow };
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>())).ReturnsAsync((user, _testPasswordHash));

        var refresh = new Mock<IRefreshTokenService>();
        refresh.Setup(x => x.IssueForPassword(user.UserId, _testPasswordHash, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Database unavailable."));

        using var app = new FinanceManagerApiTestApp(services =>
        {
            ConfigureServices(services);
            services.AddSingleton(users.Object);
            services.AddSingleton(refresh.Object);
        });

        using var response = await app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_testUserName, _testPassword),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.DoesNotContain("accessToken", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LoginFailsWhenAChangedHashCannotBeReadAgain()
    {
        var user = new User { UserId = 99, Login = _testUserName, CreationDate = DateTime.UtcNow };
        var users = new Mock<IUserRepository>();
        users.SetupSequence(x => x.GetCredentials(_testUserName, It.IsAny<CancellationToken>()))
            .ReturnsAsync((user, _testPasswordHash))
            .ThrowsAsync(new InvalidOperationException("Database unavailable."));

        var refresh = new Mock<IRefreshTokenService>();
        refresh.Setup(x => x.IssueForPassword(user.UserId, _testPasswordHash, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        using var app = new FinanceManagerApiTestApp(services =>
        {
            ConfigureServices(services);
            services.AddSingleton(users.Object);
            services.AddSingleton(refresh.Object);
        });

        using var response = await app.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_testUserName, _testPassword),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Theory]
    [InlineData("guest")]
    [InlineData("Guest")]
    [InlineData("GUEST")]
    public async Task Login_AsGuest_IssuesEphemeralTokenWithGuestClaim(string guestLogin)
    {
        LoginRequestModel request = new(guestLogin, "anything");

        var response = await Client.PostAsJsonAsync("api/Login", request, cancellationToken: TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LoginResponseModel>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body.AccessToken));
        // Guest ids are minted as negative ints by the session store to avoid colliding with real identity-column ids.
        Assert.True(body.UserId < 0, $"Expected negative ephemeral guest id, got {body.UserId}");

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(body.AccessToken);
        Assert.Equal("true", jwt.Claims.SingleOrDefault(c => c.Type == "isGuest")?.Value);
    }

    [Fact]
    public async Task Login_AsGuest_AllocatesDistinctSandboxPerLogin()
    {
        var first = await Client.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), cancellationToken: TestContext.Current.CancellationToken);
        var second = await Client.PostAsJsonAsync("api/Login", new LoginRequestModel("guest", "anything"), cancellationToken: TestContext.Current.CancellationToken);

        var firstBody = await first.Content.ReadFromJsonAsync<LoginResponseModel>(cancellationToken: TestContext.Current.CancellationToken);
        var secondBody = await second.Content.ReadFromJsonAsync<LoginResponseModel>(cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(firstBody);
        Assert.NotNull(secondBody);
        Assert.NotEqual(firstBody.UserId, secondBody.UserId);
    }

    [Fact]
    public async Task Login_PreflightRequest_ReturnsCorsHeaders()
    {
        // arrange
        using var request = new HttpRequestMessage(HttpMethod.Options, "api/Login");
        request.Headers.Add("Origin", "https://localhost:7206");
        request.Headers.Add("Access-Control-Request-Method", HttpMethod.Post.Method);
        request.Headers.Add("Access-Control-Request-Headers", "content-type");

        // act
        using var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("https://localhost:7206", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains(HttpMethod.Post.Method, response.Headers.GetValues("Access-Control-Allow-Methods").Single(), StringComparison.OrdinalIgnoreCase);
    }

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase?.Dispose();
        _testDatabase = null;
        GC.SuppressFinalize(this);
    }
}