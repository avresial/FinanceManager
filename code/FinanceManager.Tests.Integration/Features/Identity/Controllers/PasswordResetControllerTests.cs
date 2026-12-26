using FinanceManager.Application.Identity;
using FinanceManager.Domain.Identity.Commands;
using System.Net;
using System.Text.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class PasswordResetControllerTests
{
    private const string _login = "reset.user@example.test";
    private const string _unknownLogin = "ghost.user@example.test";
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Availability_WithCompleteConfiguration_ReturnsJsonTrue()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;

        var response = await harness.Client.GetAsync("api/PasswordReset/availability", ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        response.EnsureSuccessStatusCode();
        Assert.Equal("true", body);
    }

    [Fact]
    public async Task ForgotPassword_KnownAccount_ReturnsMessageAndMailsOneLinkToPublicBaseUrl()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7001);

        var response = await harness.ForgotAsync(_login);
        var json = await response.Content.ReadAsStringAsync(ct);

        response.EnsureSuccessStatusCode();
        var body = JsonSerializer.Deserialize<ForgotPasswordResponse>(json, _jsonOptions);
        Assert.False(string.IsNullOrWhiteSpace(body?.Message));

        await harness.DrainAsync();
        var mail = Assert.Single(harness.Sender.Sent);
        Assert.Equal(_login, mail.Address);
        Assert.Equal(30, mail.ValidityMinutes);
        Assert.StartsWith(PasswordResetHarness.PublicBaseUrl + "reset-password#token=", mail.Link.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordResetHarness.TokenFrom(mail.Link), json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForgotPassword_KnownAndUnknownAccount_ReturnIdenticalResponses_AndOnlyKnownAccountIsMailed()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7002);

        var known = await harness.ForgotAsync(_login);
        var unknown = await harness.ForgotAsync(_unknownLogin);
        var knownBody = await known.Content.ReadAsStringAsync(ct);
        var unknownBody = await unknown.Content.ReadAsStringAsync(ct);

        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(known.Content.Headers.ContentType?.ToString(), unknown.Content.Headers.ContentType?.ToString());
        Assert.Equal(knownBody, unknownBody);
        await harness.DrainAsync();
        Assert.Equal(_login, Assert.Single(harness.Sender.Sent).Address);
    }

    [Fact]
    public async Task ForgotPassword_StoresOnlySha256HashOfToken_ExpiringAfterValidityWindow()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7003);

        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);
        var stored = Assert.Single(await harness.ResetTokensAsync(7003));
        Assert.Equal(PasswordResetHarness.HashOf(raw), stored.TokenHash);
        Assert.NotEqual(raw, stored.TokenHash);
        Assert.Equal(PasswordResetHarness.StartUtc.AddMinutes(30), stored.ExpiresAt);
        Assert.Null(stored.UsedAt);
    }

    [Fact]
    public async Task ResetPassword_ValidToken_SetsEncryptedNewPassword()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7004);
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        var reset = await harness.ResetAsync(raw, "brand-new-password");

        reset.EnsureSuccessStatusCode();
        Assert.Equal(PasswordEncryptionProvider.EncryptPassword("brand-new-password"), await harness.StoredPasswordAsync(7004));
    }

    [Fact]
    public async Task ResetPassword_UnknownToken_ReturnsBadRequest()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7005);

        var reset = await harness.ResetAsync("not-a-real-token", "brand-new-password");

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.Equal(PasswordEncryptionProvider.EncryptPassword(PasswordResetHarness.OriginalPassword), await harness.StoredPasswordAsync(7005));
    }

    [Fact]
    public async Task ResetPassword_ShortPassword_IsRejectedWithoutConsumingToken()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7006);
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        var raw = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);

        var tooShort = await harness.ResetAsync(raw, new string('p', 11));
        var valid = await harness.ResetAsync(raw, new string('p', 12));

        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
    }
}