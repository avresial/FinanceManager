using FinanceManager.Application.Identity;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure.Features.Identity.Repositories;
using FinanceManager.Infrastructure.Features.Mcp.OAuth;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenIddict.EntityFrameworkCore.Models;
using System.Net;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class PasswordResetLifecycleTests
{
    [Theory]
    [InlineData(14, HttpStatusCode.OK)]
    [InlineData(15, HttpStatusCode.BadRequest)]
    public async Task ResetPassword_TokenStopsWorkingAtValidityBoundary(int minutesAfterIssue, HttpStatusCode expected)
    {
        using var harness = new PasswordResetHarness(options => options.TokenValidityMinutes = 15);
        await harness.SeedUserAsync("expiry.user@example.test", 7101);
        (await harness.ForgotAsync("expiry.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        harness.Clock.Advance(TimeSpan.FromMinutes(minutesAfterIssue));
        var reset = await harness.ResetAsync(raw, "brand-new-password");

        Assert.Equal(expected, reset.StatusCode);
    }

    [Fact]
    public async Task ResetPassword_SecondRedemptionOfSameToken_IsRejectedAndKeepsFirstPassword()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync("used.user@example.test", 7102);
        (await harness.ForgotAsync("used.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        (await harness.ResetAsync(raw, "first-new-password")).EnsureSuccessStatusCode();
        var second = await harness.ResetAsync(raw, "second-new-password");

        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Equal(PasswordEncryptionProvider.EncryptPassword("first-new-password"), await harness.StoredPasswordAsync(7102));
    }

    [Fact]
    public async Task ForgotPassword_SecondRequest_ReplacesEarlierLink()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync("replaced.user@example.test", 7103);

        (await harness.ForgotAsync("replaced.user@example.test")).EnsureSuccessStatusCode();
        (await harness.ForgotAsync("replaced.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var olderRaw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[0].Link);
        var newerRaw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[1].Link);

        var older = await harness.ResetAsync(olderRaw, "older-link-password");
        var newer = await harness.ResetAsync(newerRaw, "newer-link-password");

        Assert.Equal(HttpStatusCode.BadRequest, older.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newer.StatusCode);
        Assert.Equal(PasswordEncryptionProvider.EncryptPassword("newer-link-password"), await harness.StoredPasswordAsync(7103));
    }

    [Fact]
    public async Task ResetPassword_InvalidExpiredAndUsedTokens_ReturnIdenticalBadRequests()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync("expired.user@example.test", 7104);
        await harness.SeedUserAsync("consumed.user@example.test", 7105);
        (await harness.ForgotAsync("expired.user@example.test")).EnsureSuccessStatusCode();
        (await harness.ForgotAsync("consumed.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var expiredRaw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[0].Link);
        var usedRaw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[1].Link);
        (await harness.ResetAsync(usedRaw, "consumed-password")).EnsureSuccessStatusCode();

        harness.Clock.Advance(TimeSpan.FromMinutes(31));
        var expired = await harness.ResetAsync(expiredRaw, "expired-password");
        var used = await harness.ResetAsync(usedRaw, "consumed-password-again");
        var invalid = await harness.ResetAsync("never-issued-token", "invalid-password");

        var expiredBody = await expired.Content.ReadAsStringAsync(ct);
        var usedBody = await used.Content.ReadAsStringAsync(ct);
        var invalidBody = await invalid.Content.ReadAsStringAsync(ct);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, used.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(expiredBody, usedBody);
        Assert.Equal(expiredBody, invalidBody);
    }

    [Fact]
    public async Task ResetPassword_ConcurrentRedemptionsOfOneToken_ExactlyOneSucceeds()
    {
        // Release both requests into the same repository at once to exercise the account write lock.
        var rendezvous = new ReadRendezvous(parties: 2);
        using var harness = new PasswordResetHarness(configureServices: services =>
        {
            services.RemoveAll<IPasswordResetTokenRepository>();
            services.AddScoped<IPasswordResetTokenRepository>(provider => new ReadBarrierTokenRepository(
                new PasswordResetTokenRepository(provider.GetRequiredService<AppDbContext>(),
                    provider.GetRequiredService<McpOAuthGrantRevoker>(), provider.GetRequiredService<IDateTimeProvider>()),
                rendezvous));
        });
        await harness.SeedUserAsync("race.user@example.test", 7106);
        (await harness.ForgotAsync("race.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        var responses = await Task.WhenAll(
            harness.ResetAsync(raw, "first-racing-password"),
            harness.ResetAsync(raw, "second-racing-password"));

        Assert.Equal(1, responses.Count(response => response.IsSuccessStatusCode));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.BadRequest));
        var winningPassword = responses[0].IsSuccessStatusCode ? "first-racing-password" : "second-racing-password";
        Assert.Equal(PasswordEncryptionProvider.EncryptPassword(winningPassword), await harness.StoredPasswordAsync(7106));
    }

    [Fact]
    public async Task SuccessfulReset_RevokesAllRefreshSessionsOfThatUser_AndNoOthers()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync("sessions.user@example.test", 7107);
        await harness.SeedUserAsync("bystander.user@example.test", 7108);
        var firstSession = await harness.IssueRefreshTokenAsync(7107);
        var secondSession = await harness.IssueRefreshTokenAsync(7107);
        var bystanderSession = await harness.IssueRefreshTokenAsync(7108);
        (await harness.ForgotAsync("sessions.user@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        (await harness.ResetAsync(raw, "brand-new-password")).EnsureSuccessStatusCode();

        Assert.IsNotType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(firstSession));
        Assert.IsNotType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(secondSession));
        Assert.IsType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(bystanderSession));
    }

    [Fact]
    public async Task SuccessfulReset_RevokesMcpAuthorizationsAndTokensOnlyForThatSubject()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync("mcp-reset@example.test", 7110);
        await using var scope = harness.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var authorizations = db.Set<OpenIddictEntityFrameworkCoreAuthorization>();
        var tokens = db.Set<OpenIddictEntityFrameworkCoreToken>();
        authorizations.AddRange(
            new OpenIddictEntityFrameworkCoreAuthorization { Id = "reset-grant", Subject = "7110", Status = Statuses.Valid },
            new OpenIddictEntityFrameworkCoreAuthorization { Id = "other-grant", Subject = "7111", Status = Statuses.Valid });
        tokens.AddRange(
            new OpenIddictEntityFrameworkCoreToken { Id = "reset-token-id", Subject = "7110", Status = Statuses.Valid },
            new OpenIddictEntityFrameworkCoreToken { Id = "other-token-id", Subject = "7111", Status = Statuses.Valid });
        await db.SaveChangesAsync(ct);

        (await harness.ForgotAsync("mcp-reset@example.test")).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);
        (await harness.ResetAsync(raw, "brand-new-password")).EnsureSuccessStatusCode();

        var authStatus = await authorizations.AsNoTracking().ToDictionaryAsync(x => x.Id!, x => x.Status, ct);
        var tokenStatus = await tokens.AsNoTracking().ToDictionaryAsync(x => x.Id!, x => x.Status, ct);
        Assert.Equal(Statuses.Revoked, authStatus["reset-grant"]);
        Assert.Equal(Statuses.Revoked, tokenStatus["reset-token-id"]);
        Assert.Equal(Statuses.Valid, authStatus["other-grant"]);
        Assert.Equal(Statuses.Valid, tokenStatus["other-token-id"]);
    }

    [Fact]
    public async Task RejectedReset_LeavesRefreshSessionsUsable()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync("untouched.user@example.test", 7109);
        var session = await harness.IssueRefreshTokenAsync(7109);

        var reset = await harness.ResetAsync("never-issued-token", "brand-new-password");

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.IsType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(session));
    }

    /// <summary>Makes every redemption wait until <c>parties</c> requests have arrived, then proceeds.</summary>
    private sealed class ReadRendezvous(int parties)
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public async Task Arrive()
        {
            if (Interlocked.Increment(ref _arrived) == parties) _released.TrySetResult();

            // Fail-safe only: a missed rendezvous ends in a wrong outcome, never in a hang.
            await _released.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class ReadBarrierTokenRepository(IPasswordResetTokenRepository inner, ReadRendezvous rendezvous)
        : IPasswordResetTokenRepository
    {
        public async Task<bool> TryReset(string tokenHash, string password, DateTime now, CancellationToken cancellationToken)
        {
            await rendezvous.Arrive();
            return await inner.TryReset(tokenHash, password, now, cancellationToken);
        }

        public Task<bool> TryIssue(PasswordResetToken token, DateTime windowStart, int accountLimit, CancellationToken cancellationToken) =>
            inner.TryIssue(token, windowStart, accountLimit, cancellationToken);

        public Task Discard(string tokenHash, CancellationToken cancellationToken) => inner.Discard(tokenHash, cancellationToken);

        public Task<bool> TryChangePassword(int userId, string? currentPassword, string newPassword, CancellationToken cancellationToken) =>
            inner.TryChangePassword(userId, currentPassword, newPassword, cancellationToken);

        public Task<bool> WasPasswordChangedSince(int userId, DateTime since, CancellationToken cancellationToken) =>
            inner.WasPasswordChangedSince(userId, since, cancellationToken);
    }
}