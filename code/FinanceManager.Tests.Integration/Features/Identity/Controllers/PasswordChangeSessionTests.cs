using FinanceManager.Application.Commands.Login;
using FinanceManager.Domain.Identity.Commands;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.EntityFrameworkCore.Models;
using System.Net;
using System.Net.Http.Json;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class PasswordChangeSessionTests
{
    private const string _login = "change.user@example.test";

    [Fact]
    public async Task PasswordChange_EndsLinksOtherSessionsAndGrants_AndKeepsThisBrowserSignedIn()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7401);
        var otherSession = await harness.IssueRefreshTokenAsync(7401);
        await using var scope = harness.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var grant = new OpenIddictEntityFrameworkCoreAuthorization { Id = "change-grant", Subject = "7401", Status = Statuses.Valid };
        db.Add(grant);
        await db.SaveChangesAsync(ct);
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var link = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);
        var ownSession = RefreshCookie(await SignIn(harness, PasswordResetHarness.OriginalPassword));

        var change = await ChangePassword(harness, 7401, PasswordResetHarness.OriginalPassword, "changed-password");

        change.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await harness.ResetAsync(link, "late-link-password")).StatusCode);
        Assert.IsType<RefreshTokenRotationResult.Revoked>(await harness.RotateRefreshTokenAsync(otherSession));
        Assert.IsType<RefreshTokenRotationResult.Revoked>(await harness.RotateRefreshTokenAsync(ownSession));
        Assert.IsType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(RefreshCookie(change)));
        await db.Entry(grant).ReloadAsync(ct);
        Assert.Equal(Statuses.Revoked, grant.Status);
    }

    [Fact]
    public async Task PasswordChange_WithWrongCurrentPassword_ChangesNothing()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7402);
        var session = await harness.IssueRefreshTokenAsync(7402);
        await SignIn(harness, PasswordResetHarness.OriginalPassword);

        var change = await ChangePassword(harness, 7402, "not-the-password", "changed-password");

        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
        Assert.False(change.Headers.Contains("Set-Cookie"));
        Assert.IsType<RefreshTokenRotationResult.Rotated>(await harness.RotateRefreshTokenAsync(session));
        await SignIn(harness, PasswordResetHarness.OriginalPassword);
    }

    private static async Task<HttpResponseMessage> SignIn(PasswordResetHarness harness, string password)
    {
        var ct = TestContext.Current.CancellationToken;
        var response = await harness.Client.PostAsJsonAsync("api/Login", new LoginRequestModel(_login, password), ct);
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<LoginResponseModel>(ct);
        harness.Client.DefaultRequestHeaders.Authorization = new("Bearer", session!.AccessToken);
        return response;
    }

    private static Task<HttpResponseMessage> ChangePassword(PasswordResetHarness harness, int userId, string current, string password) =>
        harness.Client.PutAsJsonAsync("api/User/UpdatePassword",
            new UpdatePassword(userId, password, current), TestContext.Current.CancellationToken);

    private static string RefreshCookie(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie").Single(x => x.Contains("path=/api/Auth", StringComparison.OrdinalIgnoreCase))
            .Split(';')[0].Split('=', 2)[1];
}