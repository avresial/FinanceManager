using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Shared.Options;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

[Collection("api")]
[Trait("Category", "Integration")]
public sealed class PasswordResetDeliveryTests
{
    private const string _login = "delivery.user@example.test";
    private const string _unknownLogin = "nobody.user@example.test";

    public static TheoryData<string> IncompleteConfigurations =>
    [
        "MissingSmtpHost",
        "MissingSenderAddress",
        "MissingPublicBaseUrl",
        "UsernameWithoutPassword",
        "PasswordWithoutUsername",
        "UnencryptedRemoteRelay",
    ];

    [Theory]
    [MemberData(nameof(IncompleteConfigurations))]
    public async Task IncompleteOrUnsafeConfiguration_ReportsUnavailable_AndRejectsBothPosts(string scenario)
    {
        using var harness = new PasswordResetHarness(options => BreakConfiguration(options, scenario));
        await harness.SeedUserAsync(_login, 7301);

        var available = await harness.IsAvailableAsync();
        var forgot = await harness.ForgotAsync(_login);
        var reset = await harness.ResetAsync("any-token-value", "brand-new-password");

        Assert.False(available);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, forgot.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reset.StatusCode);
        Assert.Empty(harness.Sender.Sent);
        Assert.Empty(await harness.ResetTokensAsync(7301));
    }

    [Fact]
    public async Task LoopbackRelayWithoutTls_IsAvailable()
    {
        using var harness = new PasswordResetHarness(options =>
        {
            options.SmtpHost = "localhost";
            options.SmtpSecurity = "None";
        });

        Assert.True(await harness.IsAvailableAsync());
    }

    [Fact]
    public async Task CredentialsSuppliedTogether_AreAvailable()
    {
        using var harness = new PasswordResetHarness(options =>
        {
            options.SmtpUsername = "mailer";
            options.SmtpPassword = "mailer-secret";
        });

        Assert.True(await harness.IsAvailableAsync());
    }

    [Fact]
    public async Task FailingMailSender_KeepsResponseIdenticalToUnknownAccount()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7302);
        harness.Sender.FailWith = new IOException("relay refused the connection");

        var known = await harness.ForgotAsync(_login);
        var unknown = await harness.ForgotAsync(_unknownLogin);
        var knownBody = await known.Content.ReadAsStringAsync(ct);
        var unknownBody = await unknown.Content.ReadAsStringAsync(ct);

        Assert.Equal(HttpStatusCode.OK, known.StatusCode);
        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(knownBody, unknownBody);
        await harness.DrainAsync();
        var token = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);
        Assert.DoesNotContain(token, knownBody, StringComparison.Ordinal);
        AssertLogsHold(harness, _login, token);
    }

    [Fact]
    public async Task FailedDeliveries_DoNotUseUpTheAddressOrAccountLimit()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7305);
        harness.Sender.FailWith = new IOException("relay refused the connection");
        for (var attempt = 0; attempt < 6; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        Assert.Equal(6, harness.Sender.Sent.Count);
        Assert.Empty(await harness.ResetTokensAsync(7305));

        harness.Sender.FailWith = null;
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();

        var raw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[^1].Link);
        Assert.Equal(HttpStatusCode.OK, (await harness.ResetAsync(raw, "brand-new-password")).StatusCode);
    }

    [Fact]
    public async Task EndlesslyFailingAddress_IsStoppedAfterABoundedNumberOfMails_AndFreeAgainLater()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7308);
        harness.Sender.FailWith = new IOException("relay refused the connection");

        for (var attempt = 0; attempt < 30; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        // Ten free failures, then the three the account limit allows.
        Assert.Equal(13, harness.Sender.Sent.Count);

        harness.Clock.Advance(TimeSpan.FromMinutes(61));
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        Assert.Equal(14, harness.Sender.Sent.Count);
    }

    [Fact]
    public async Task FullQueue_KeepsTheAnswer_WarnsOnceWithoutAddress_AndRecovers()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7306);
        await harness.SeedUserAsync("later.user@example.test", 7307);
        var worker = harness.Services.GetRequiredService<PasswordResetEmailWorker>();
        var sendStarted = harness.Sender.BlockNextSend();
        var accepted = await harness.ForgotAsync(_login);
        await sendStarted.WaitAsync(ct);

        for (var index = 0; index < 256; index++)
            worker.Enqueue($"filler-{index}@example.test");
        var dropped = await harness.ForgotAsync("dropped.user@example.test");
        await harness.ForgotAsync("dropped.user@example.test");

        Assert.Equal(accepted.StatusCode, dropped.StatusCode);
        Assert.Equal(await accepted.Content.ReadAsStringAsync(ct), await dropped.Content.ReadAsStringAsync(ct));
        Assert.Single(harness.Logs.Messages, message => message.Contains("queue is full", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Logs.Messages, message => message.Contains("dropped.user", StringComparison.OrdinalIgnoreCase));

        harness.Sender.ReleaseBlockedSend();
        for (var wait = 0; wait < 100 && harness.Sender.Sent.Count < 2; wait++)
        {
            worker.Enqueue("later.user@example.test");
            await Task.Delay(50, ct);
        }

        Assert.Equal("later.user@example.test", harness.Sender.Sent[1].Address);
    }

    [Fact]
    public async Task BlockedMailSend_DoesNotDelayRedeemingItsToken()
    {
        // The link is persisted before mail goes out, so a token can be redeemed while its send is still in flight.
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7303);
        var sendStarted = harness.Sender.BlockNextSend();

        var forgot = harness.ForgotAsync(_login);
        await sendStarted.WaitAsync(ct);
        var raw = PasswordResetHarness.TokenFrom(harness.Sender.Sent[^1].Link);
        (await forgot.WaitAsync(TimeSpan.FromSeconds(10), ct)).EnsureSuccessStatusCode();
        var reset = await harness.ResetAsync(raw, "brand-new-password");

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        harness.Sender.ReleaseBlockedSend();
    }

    [Fact]
    public async Task KnownAccountRequest_LogsNeitherAddressNorToken()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7304);

        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        var token = PasswordResetHarness.TokenFrom(Assert.Single(harness.Sender.Sent).Link);
        AssertLogsHold(harness, _login, token);
    }

    [Fact]
    public async Task RejectedReset_LogsNeitherSubmittedTokenNorPassword()
    {
        using var harness = new PasswordResetHarness();
        const string submittedToken = "submitted-but-invalid-token";
        const string submittedPassword = "submitted-new-password";

        var reset = await harness.ResetAsync(submittedToken, submittedPassword);

        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
        Assert.NotEmpty(harness.Logs.Messages);
        Assert.DoesNotContain(harness.Logs.Messages, message => message.Contains(submittedToken, StringComparison.Ordinal));
        Assert.DoesNotContain(harness.Logs.Messages, message => message.Contains(submittedPassword, StringComparison.Ordinal));
    }

    private static void AssertLogsHold(PasswordResetHarness harness, string address, string rawToken)
    {
        Assert.DoesNotContain(harness.Logs.Messages, message => message.Contains(address, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(harness.Logs.Messages, message => message.Contains(rawToken, StringComparison.Ordinal));
    }

    private static void BreakConfiguration(PasswordResetOptions options, string scenario)
    {
        // null! models an unset value without a nullability warning, whichever way the property is declared.
        switch (scenario)
        {
            case "MissingSmtpHost":
                options.SmtpHost = null!;
                break;
            case "MissingSenderAddress":
                options.SenderAddress = null!;
                break;
            case "MissingPublicBaseUrl":
                options.PublicBaseUrl = null!;
                break;
            case "UsernameWithoutPassword":
                options.SmtpUsername = "mailer";
                options.SmtpPassword = null!;
                break;
            case "PasswordWithoutUsername":
                options.SmtpUsername = null!;
                options.SmtpPassword = "mailer-secret";
                break;
            case "UnencryptedRemoteRelay":
                // "None" is only allowed for a loopback development relay; mail.example.test is remote.
                options.SmtpSecurity = "None";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown configuration scenario.");
        }
    }
}