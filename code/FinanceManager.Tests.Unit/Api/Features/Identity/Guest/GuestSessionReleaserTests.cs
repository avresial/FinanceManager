using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Collection("Api")]
[Trait("Category", "Unit")]
public class GuestSessionReleaserTests
{
    private readonly FakeClock _clock = new();
    private readonly InMemoryDatabaseRoot _root = new();
    private readonly GuestSessionStore _store;
    private readonly GuestSessionReleaser _releaser;

    public GuestSessionReleaserTests()
    {
        _store = new GuestSessionStore(Options.Create(new GuestSessionOptions { MaxActiveSessions = 1 }),
            Options.Create(new JwtAuthOptions { TokenValidityMins = 15 }), _clock);
        _releaser = new GuestSessionReleaser(_store, _root, NullLogger<GuestSessionReleaser>.Instance);
    }

    private AppDbContext Database(int guestId) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(GuestDatabaseNaming.DatabaseNameFor(guestId), _root).Options);

    private async Task<int> PreparedWithData()
    {
        var guestId = _store.TryReserve().GuestUserId!.Value;
        await using var database = Database(guestId);
        database.NewVisits.Add(new() { DateTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), VisitsCount = 1 });
        await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        _store.Activate(guestId);
        return guestId;
    }

    [Fact]
    public async Task ReleaseExpired_DropsTheDatabaseAndFreesThePlace()
    {
        var guestId = await PreparedWithData();
        Assert.Equal(0, _releaser.ReleaseExpired());

        _clock.Now += TimeSpan.FromMinutes(20);
        Assert.Equal(1, _releaser.ReleaseExpired());

        await using var database = Database(guestId);
        Assert.False(await database.NewVisits.AnyAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(_store.TryReserve().GuestUserId);
    }

    [Fact]
    public async Task ReleaseExpired_KeepsThePlaceUntilDatabaseCleanupSucceeds()
    {
        await PreparedWithData();
        _clock.Now += TimeSpan.FromMinutes(20);
        // Anything that is not EF's own store makes every operation on this root fail.
#pragma warning disable EF1001 // The only way to make this provider's delete fail.
        _root.Instance = new object();
#pragma warning restore EF1001

        Assert.Equal(0, _releaser.ReleaseExpired());
        Assert.Null(_store.TryReserve().GuestUserId);

#pragma warning disable EF1001 // Reset the provider root so the cleanup retry can run against a valid store.
        _root.Instance = null!;
#pragma warning restore EF1001
        Assert.Equal(1, _releaser.ReleaseExpired());
        Assert.NotNull(_store.TryReserve().GuestUserId);
    }

    [Fact]
    public async Task ReleaseExpired_LeavesASessionThatARequestStillUses()
    {
        var guestId = await PreparedWithData();
        using var use = _store.TryUse(guestId);
        _clock.Now += TimeSpan.FromMinutes(20);

        Assert.Equal(0, _releaser.ReleaseExpired());

        await using var database = Database(guestId);
        Assert.True(await database.NewVisits.AnyAsync(TestContext.Current.CancellationToken));
        Assert.Null(_store.TryReserve().GuestUserId);
    }
}