using FinanceManager.Application.Commands.Login;
using FinanceManager.Application.Identity;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public class PasswordHashUpgradeTests
{
    [Fact]
    public async Task LegacyLoginUpgradesTheTypedUnicodePasswordAndPreservesExistingSession()
    {
        const string login = "legacy-hash@example.test";
        const string password = "żółte-hasło";
        const int userId = 7401;
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(login, userId, password, legacyHash: true);
        var session = await harness.IssueRefreshTokenAsync(userId);
        var oldHash = await harness.StoredPasswordAsync(userId);

        async Task<HttpResponseMessage> Login(string suppliedPassword) =>
            await harness.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(login, suppliedPassword),
                TestContext.Current.CancellationToken);

        using var initial = await Login(password);
        initial.EnsureSuccessStatusCode();

        var upgradedHash = await harness.StoredPasswordAsync(userId);
        Assert.True(oldHash != upgradedHash);
        Assert.True(PasswordHash.Verify(password, upgradedHash, out var needsUpgrade));
        Assert.False(needsUpgrade);
        Assert.IsType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(session));

        using var scope = harness.Services.CreateScope();
        var passwords = scope.ServiceProvider.GetRequiredService<IPasswordResetTokenRepository>();
        Assert.False(await passwords.WasPasswordChangedSince(userId, DateTime.MinValue, TestContext.Current.CancellationToken));

        using var wrong = await Login("???te-has?o");
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Equal(1, (await users.GetLoginThrottlingState(login))?.FailedAttempts);

        using var upgraded = await Login(password);
        upgraded.EnsureSuccessStatusCode();
        Assert.True(upgradedHash == await harness.StoredPasswordAsync(userId));
    }
}