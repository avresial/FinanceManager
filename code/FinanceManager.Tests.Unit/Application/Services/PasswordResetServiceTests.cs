using FinanceManager.Application.Identity;
using FinanceManager.Application.Identity.PasswordReset;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using Microsoft.Extensions.Options;
using Moq;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace FinanceManager.Tests.Unit.Application.Services;

public class PasswordResetServiceTests
{
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IPasswordResetTokenRepository> _tokens = new();
    private readonly DateTime _now = new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);

    private PasswordResetService CreateService()
    {
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(_now);
        return new(_users.Object, _tokens.Object, Options.Create(new PasswordResetOptions()), clock.Object);
    }

    [Fact]
    public async Task KnownAddressStoresOnlyHashWithExpiryAndAccountLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        const string login = "member@example.test";
        _users.Setup(x => x.GetUser(login)).ReturnsAsync(new User { Login = login, UserId = 42, CreationDate = _now });
        PasswordResetToken? stored = null;
        _tokens.Setup(x => x.TryIssue(It.IsAny<PasswordResetToken>(), _now.AddHours(-1), 3, ct))
            .Callback<PasswordResetToken, DateTime, int, CancellationToken>((token, _, _, _) => stored = token)
            .ReturnsAsync(true);

        var rawToken = Assert.IsType<string>(await CreateService().RequestReset(login, ct));

        Assert.Matches("^[A-Za-z0-9_-]{43}$", rawToken);
        Assert.NotNull(stored);
        Assert.Equal(42, stored.UserId);
        Assert.Equal(_now.AddMinutes(30), stored.ExpiresAt);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))), stored.TokenHash);
    }

    [Theory]
    [InlineData("unknown@example.test", null)]
    [InlineData("guest", -1)]
    [InlineData("demo", 14)]
    [InlineData("testuser", 15)]
    public async Task UnknownAndDemoAccountsNeverGetTokens(string login, int? userId)
    {
        _users.Setup(x => x.GetUser(login)).ReturnsAsync(userId is int id
            ? new User { Login = login, UserId = id, CreationDate = _now }
            : null);

        Assert.Null(await CreateService().RequestReset(login, TestContext.Current.CancellationToken));
        _tokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AccountLimitPreventsReturningTheRawToken()
    {
        var ct = TestContext.Current.CancellationToken;
        const string login = "member@example.test";
        _users.Setup(x => x.GetUser(login)).ReturnsAsync(new User { Login = login, UserId = 42, CreationDate = _now });
        _tokens.Setup(x => x.TryIssue(It.IsAny<PasswordResetToken>(), _now.AddHours(-1), 3, ct)).ReturnsAsync(false);

        Assert.Null(await CreateService().RequestReset(login, ct));
        _tokens.Verify(x => x.TryIssue(It.IsAny<PasswordResetToken>(), _now.AddHours(-1), 3, ct), Times.Once);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public async Task UsesSharedNewPasswordRule(int length, bool allowed)
    {
        var ct = TestContext.Current.CancellationToken;
        const string token = "invented-token";
        var password = new string('p', length);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        _tokens.Setup(x => x.TryReset(digest, It.IsAny<string>(), _now, ct))
            .Callback<string, string, DateTime, CancellationToken>((_, hash, _, _) =>
            {
                Assert.True(PasswordHash.Verify(password, hash, out var needsUpgrade));
                Assert.False(needsUpgrade);
            })
            .ReturnsAsync(true);

        Assert.Equal(allowed, await CreateService().ResetPassword(token, password, ct));
        _tokens.Verify(x => x.TryReset(digest, It.IsAny<string>(), _now, ct), allowed ? Times.Once() : Times.Never());
    }
}