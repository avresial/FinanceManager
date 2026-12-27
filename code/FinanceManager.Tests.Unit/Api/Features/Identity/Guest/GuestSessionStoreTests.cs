using FinanceManager.Api;
using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Shared.Diagnostics;
using FinanceManager.Domain.Identity.Entities;
using Microsoft.Extensions.Options;
using System.Diagnostics.Metrics;
using System.IdentityModel.Tokens.Jwt;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Collection("Api")]
[Trait("Category", "Unit")]
public class GuestSessionStoreTests
{
    private readonly FakeClock _clock = new();

    // A 15 minute token plus the tolerance its validation allows.
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(20);

    private GuestSessionStore CreateStore(int max = 3, int maxPerAddress = 5, int concurrent = 10, int waiting = 0, int tokenMinutes = 15) => new(
        Options.Create(new GuestSessionOptions
        {
            MaxActiveSessions = max,
            MaxSessionsPerClientAddress = maxPerAddress,
            MaxConcurrentPreparations = concurrent,
            MaxWaitingPreparations = waiting,
        }),
        Options.Create(new JwtAuthOptions { Key = new string('k', 64), TokenValidityMins = tokenMinutes }),
        _clock);

    private static int Prepared(GuestSessionStore store)
    {
        var guestId = store.TryReserve().GuestUserId!.Value;
        store.Activate(guestId);
        return guestId;
    }

    [Fact]
    public void TryReserve_MintsNegativeUniqueIds()
    {
        var store = CreateStore();

        var first = store.TryReserve().GuestUserId;
        var second = store.TryReserve().GuestUserId;

        Assert.True(first < 0);
        Assert.True(second < 0);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TryReserve_AfterARestart_DoesNotReviveATokenFromThePreviousRun()
    {
        var oldTokenId = Prepared(CreateStore());
        var restarted = CreateStore();

        var newId = Prepared(restarted);

        Assert.NotEqual(oldTokenId, newId);
        Assert.Null(restarted.TryUse(oldTokenId));
    }

    [Fact]
    public async Task TryReserve_ManyAtOnceWithOnePlaceLeft_AdmitsExactlyOne()
    {
        var store = CreateStore(max: 5, concurrent: 100);
        for (var i = 0; i < 4; i++) Prepared(store);
        using var start = new ManualResetEventSlim();
        var attempts = Enumerable.Range(0, 64).Select(_ => Task.Run(() =>
        {
            start.Wait();
            return store.TryReserve();
        })).ToArray();

        start.Set();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, x => x.GuestUserId is not null);
        Assert.All(results.Where(x => x.GuestUserId is null), x => Assert.Equal(GuestRefusalReason.Full, x.Refusal));
    }

    [Fact]
    public void TryReserve_Full_SaysWhenTheEarliestSessionExpires()
    {
        var store = CreateStore(max: 2);
        Prepared(store);
        _clock.Now += TimeSpan.FromMinutes(5);
        Prepared(store);

        var refused = store.TryReserve();

        Assert.Equal(TimeSpan.FromMinutes(15), refused.RetryAfter);
    }

    [Fact]
    public void TryReserve_LimitsEachClientAddressIndependently_AndCountsPreparingSessions()
    {
        var store = CreateStore(max: 20, maxPerAddress: 5, concurrent: 20);
        var clientA = Enumerable.Range(0, 5).Select(_ => store.TryReserve("192.0.2.10")).ToArray();

        var refused = store.TryReserve("192.0.2.10");
        var clientB = store.TryReserve("192.0.2.11");

        Assert.All(clientA, reservation => Assert.NotNull(reservation.GuestUserId));
        Assert.Equal(GuestRefusalReason.Full, refused.Refusal);
        Assert.NotNull(clientB.GuestUserId);
    }

    [Fact]
    public void TryReserve_TooManyBeingPrepared_IsBusyWithoutTakingAPlace()
    {
        var store = CreateStore(max: 10, concurrent: 1, waiting: 1);
        var first = store.TryReserve().GuestUserId!.Value;
        store.TryReserve();

        var refused = store.TryReserve();

        Assert.Equal(GuestRefusalReason.Busy, refused.Refusal);
        Assert.Equal(GuestSessionStore.BusyRetryAfter, refused.RetryAfter);

        store.Activate(first);
        Assert.NotNull(store.TryReserve().GuestUserId);
    }

    [Fact]
    public void Remove_GivesThePlaceBackOnlyOnce()
    {
        var store = CreateStore(max: 1, concurrent: 1);
        var guestId = store.TryReserve().GuestUserId!.Value;

        Assert.True(store.Remove(guestId));
        Assert.False(store.Remove(guestId));

        Assert.NotNull(store.TryReserve().GuestUserId);
        Assert.Null(store.TryReserve().GuestUserId);
    }

    [Fact]
    public void ExpireForCleanup_KeepsThePlaceUntilCleanupCanRemoveTheDatabase()
    {
        var store = CreateStore(max: 1, concurrent: 1);
        var guestId = store.TryReserve("192.0.2.10").GuestUserId!.Value;

        store.ExpireForCleanup(guestId);

        Assert.Null(store.TryUse(guestId));
        Assert.Contains(guestId, store.GetExpired());
        Assert.Null(store.TryReserve("192.0.2.10").GuestUserId);

        Assert.True(store.Remove(guestId));
        Assert.NotNull(store.TryReserve("192.0.2.10").GuestUserId);
    }

    [Fact]
    public void Gauges_ReturnToZeroHoweverASessionEnds()
    {
        var totals = new Dictionary<string, long>();
        var thread = Environment.CurrentManagedThreadId;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meters) =>
        {
            if (instrument.Meter.Name == FinanceManagerTelemetry.MeterName && instrument.Name.StartsWith("financemanager.guest.", StringComparison.Ordinal))
                meters.EnableMeasurementEvents(instrument);
        };
        // The meter is shared by the whole test run, so only this test's own thread is counted.
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (Environment.CurrentManagedThreadId == thread)
                totals[instrument.Name] = totals.GetValueOrDefault(instrument.Name) + value;
        });
        listener.Start();
        var store = CreateStore();

        var prepared = Prepared(store);
        var abandoned = store.TryReserve().GuestUserId!.Value;
        Assert.Equal((2, 1), (totals["financemanager.guest.sessions"], totals["financemanager.guest.sessions_preparing"]));

        store.Remove(prepared);
        store.Remove(abandoned);
        store.Activate(abandoned);
        store.Remove(abandoned);

        Assert.Equal((0, 0), (totals["financemanager.guest.sessions"], totals["financemanager.guest.sessions_preparing"]));
    }

    [Fact]
    public void TryUse_RefusesPreparingExpiredAndUnknownSessions()
    {
        var store = CreateStore();
        var guestId = store.TryReserve().GuestUserId!.Value;
        Assert.Null(store.TryUse(guestId));

        store.Activate(guestId);
        using (var use = store.TryUse(guestId))
            Assert.NotNull(use);

        _clock.Now += _lifetime;
        Assert.Null(store.TryUse(guestId));
        Assert.Null(store.TryUse(-999));
    }

    [Fact]
    public void Activate_CountsTheLifetimeFromWhenTheTokenIsIssued_NotFromTheReservation()
    {
        var store = CreateStore();
        var guestId = store.TryReserve().GuestUserId!.Value;
        _clock.Now += TimeSpan.FromMinutes(2);
        store.Activate(guestId);

        _clock.Now += _lifetime - TimeSpan.FromSeconds(1);

        using var use = store.TryUse(guestId);
        Assert.NotNull(use);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(45)]
    public void Session_LastsAsLongAsItsTokenIsAccepted_AndItsPlaceIsFreeRightAfter(int tokenMinutes)
    {
        var store = CreateStore(max: 1, tokenMinutes: tokenMinutes);
        var guestId = store.TryReserve().GuestUserId!.Value;
        var token = new JwtTokenGenerator(Options.Create(new JwtAuthOptions
        {
            Key = new string('k', 64),
            TokenValidityMins = tokenMinutes,
        })).GenerateToken("guest", guestId, UserRole.User, isGuest: true);
        var validTo = new DateTimeOffset(new JwtSecurityTokenHandler().ReadJwtToken(token.AccessToken).ValidTo);
        // The token holds whole seconds, so it was issued less than a second after its expiry minus its lifetime.
        _clock.Now = validTo.AddMinutes(-tokenMinutes).AddSeconds(1);
        store.Activate(guestId);
        var lastAccepted = validTo + ApiSecurityExtensions.TokenClockSkew;

        _clock.Now = lastAccepted;
        using (var use = store.TryUse(guestId))
            Assert.NotNull(use);
        Assert.Null(store.TryReserve().GuestUserId);

        _clock.Now = lastAccepted.AddSeconds(2);
        Assert.Null(store.TryUse(guestId));
        Assert.Equal([guestId], store.GetExpired());
        Assert.True(store.Remove(guestId));
        Assert.NotNull(store.TryReserve().GuestUserId);
    }

    [Fact]
    public void GetExpired_SkipsSessionsStillInUseOrBeingPrepared()
    {
        var store = CreateStore();
        var idle = Prepared(store);
        var used = Prepared(store);
        store.TryReserve();
        var use = store.TryUse(used)!;

        _clock.Now += _lifetime;

        Assert.Equal([idle], store.GetExpired());
        use.Dispose();
        use.Dispose();
        Assert.Equal(new[] { used, idle }.Order(), store.GetExpired().Order());
    }
}