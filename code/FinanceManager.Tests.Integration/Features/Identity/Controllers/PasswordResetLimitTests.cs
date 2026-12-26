using FinanceManager.Api.Features.Identity.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Identity.Controllers;

/// <summary>
/// Send limits are checked one request at a time, so each assertion on a count is exact and needs no timing.
/// Limits cap mail only; every response stays the same 200 so the limit itself is not an enumeration signal.
/// </summary>
[Collection("api")]
[Trait("Category", "Integration")]
public sealed class PasswordResetLimitTests
{
    private const string _login = "limited.user@example.test";

    [Fact]
    public async Task AccountLimit_StopsMailAfterThreeRequests_WithUnchangedResponses()
    {
        using var harness = new PasswordResetHarness();
        var ct = TestContext.Current.CancellationToken;
        await harness.SeedUserAsync(_login, 7201);

        var bodies = new List<string>();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var response = await harness.ForgotAsync(_login);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync(ct));
        }

        await harness.DrainAsync();
        Assert.Equal(3, harness.Sender.Sent.Count);
        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task AddressLimit_CapsMailForOneAddressBeforeAccountLimitApplies()
    {
        using var harness = new PasswordResetHarness(options =>
        {
            options.AddressRequestLimit = 5;
            options.AccountRequestLimit = 10;
        });
        await harness.SeedUserAsync(_login, 7202);

        for (var attempt = 0; attempt < 7; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        Assert.Equal(5, harness.Sender.Sent.Count);
    }

    [Fact]
    public async Task AccountLimit_RestoresMailAfterRequestWindowPasses()
    {
        using var harness = new PasswordResetHarness(options => options.RequestWindowMinutes = 60);
        await harness.SeedUserAsync(_login, 7203);
        for (var attempt = 0; attempt < 3; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        Assert.Equal(3, harness.Sender.Sent.Count);

        harness.Clock.Advance(TimeSpan.FromMinutes(61));
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        Assert.Equal(4, harness.Sender.Sent.Count);
    }

    [Fact]
    public async Task FailedDelivery_DoesNotTakeASlotFromTheNextWindow()
    {
        using var harness = new PasswordResetHarness(options =>
        {
            options.AddressRequestLimit = 5;
            options.AccountRequestLimit = 10;
        });
        await harness.SeedUserAsync(_login, 7207);
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        harness.Clock.Advance(TimeSpan.FromMinutes(59));
        harness.Sender.FailWith = new IOException("relay refused the connection");
        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();
        await harness.DrainAsync();
        harness.Sender.FailWith = null;

        harness.Clock.Advance(TimeSpan.FromMinutes(2));
        for (var attempt = 0; attempt < 6; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        Assert.Equal(7, harness.Sender.Sent.Count);
    }

    [Fact]
    public async Task AskingForManyAddresses_DoesNotStopMailForOthers()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7206);
        var worker = harness.Services.GetRequiredService<PasswordResetEmailWorker>();
        for (var batch = 0; batch < 50; batch++)
        {
            for (var index = 0; index < 200; index++)
                worker.Enqueue($"many-{batch}-{index}@example.test");
            await harness.DrainAsync();
        }

        (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        // A drain here would hide the outcome behind its own address, so the mail itself is awaited.
        for (var wait = 0; wait < 100 && harness.Sender.Sent.Count == 0; wait++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(_login, Assert.Single(harness.Sender.Sent).Address);
    }

    [Fact]
    public async Task AccountLimit_IsPerAccount_NotSharedAcrossAccounts()
    {
        using var harness = new PasswordResetHarness();
        await harness.SeedUserAsync(_login, 7204);
        await harness.SeedUserAsync("other.limited.user@example.test", 7205);
        for (var attempt = 0; attempt < 4; attempt++)
            (await harness.ForgotAsync(_login)).EnsureSuccessStatusCode();

        (await harness.ForgotAsync("other.limited.user@example.test")).EnsureSuccessStatusCode();

        await harness.DrainAsync();
        Assert.Equal(4, harness.Sender.Sent.Count);
        Assert.Equal("other.limited.user@example.test", harness.Sender.Sent[^1].Address);
    }
}