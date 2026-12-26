using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Identity.Seeders;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Collection("Api")]
[Trait("Category", "Unit")]
public sealed class GuestLoginServiceTests : IDisposable
{
    private readonly FakeClock _clock = new();
    private readonly InMemoryDatabaseRoot _root = new();
    private readonly Mock<ILogger<GuestRefusalRecorder>> _refusalLog = new();
    private readonly IOptions<GuestSessionOptions> _options = Options.Create(new GuestSessionOptions
    {
        MaxActiveSessions = 1,
        MaxConcurrentPreparations = 1,
        PreparationWaitSeconds = 0,
    });
    private readonly GuestSessionStore _store;
    private readonly GuestPreparationGate _gate;
    private Action<int> _seeding = _ => throw new InvalidOperationException("seeding failed");
    private int _seededGuestId;

    public GuestLoginServiceTests()
    {
        _store = new GuestSessionStore(_options, _clock);
        _gate = new GuestPreparationGate(_options, TimeProvider.System);
    }

    public void Dispose() => _gate.Dispose();

    private AppDbContext Database(int guestId) => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(GuestDatabaseNaming.DatabaseNameFor(guestId), _root).Options);

    // Writes a row the way a half-finished seed would, then ends the way the test asks.
    private GuestLoginService CreateService()
    {
        var services = new ServiceCollection();
        services.AddScoped<IGuestSessionAccessor>(_ =>
        {
            var accessor = new Mock<IGuestSessionAccessor>();
            accessor.Setup(x => x.SetGuestUserId(It.IsAny<int>())).Callback<int>(id => _seededGuestId = id);
            return accessor.Object;
        });
        services.AddScoped<GuestAccountSeeder>(_ =>
        {
            using var database = Database(_seededGuestId);
            database.NewVisits.Add(new() { DateTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), VisitsCount = 1 });
            database.SaveChanges();
            _seeding(_seededGuestId);
            throw new InvalidOperationException("seeding failed");
        });

        return new GuestLoginService(_store, _gate,
            new GuestSessionReleaser(_store, _root, NullLogger<GuestSessionReleaser>.Instance),
            new GuestRefusalRecorder(_clock, _refusalLog.Object),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new JwtTokenGenerator(Options.Create(new JwtAuthOptions { Key = new string('k', 64), TokenValidityMins = 15 })),
            TimeProvider.System, NullLogger<GuestLoginService>.Instance);
    }

    private async Task AssertNothingLeft()
    {
        await using var database = Database(_seededGuestId);
        Assert.False(await database.NewVisits.AnyAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(_store.TryReserve().GuestUserId);
    }

    [Fact]
    public async Task FailedSeeding_DropsTheHalfSeededDatabaseAndGivesThePlaceBack()
    {
        var result = await CreateService().LoginAsGuest(TestContext.Current.CancellationToken);

        Assert.Null(result.Token);
        Assert.Null(result.Refusal);
        await AssertNothingLeft();
    }

    [Fact]
    public async Task CancelledSeeding_DropsTheHalfSeededDatabaseAndGivesThePlaceBack()
    {
        using var cancellation = new CancellationTokenSource();
        _seeding = _ =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };

        // The container wraps nothing, so the cancellation surfaces as it would from the seeder.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().LoginAsGuest(cancellation.Token));

        await AssertNothingLeft();
    }

    [Fact]
    public async Task NoPreparationPlaceInTime_IsBusyAndGivesThePlaceBack()
    {
        Assert.True(await _gate.TryEnter(TestContext.Current.CancellationToken));

        var result = await CreateService().LoginAsGuest(TestContext.Current.CancellationToken);

        Assert.Equal(GuestRefusalReason.Busy, result.Refusal?.Refusal);
        Assert.NotNull(_store.TryReserve().GuestUserId);
    }

    [Fact]
    public async Task Full_RefusesKeepsTheExistingSessionAndLogsOnlyWhenRefusalsStart()
    {
        var existing = _store.TryReserve().GuestUserId!.Value;
        _store.Activate(existing);
        var service = CreateService();

        var first = await service.LoginAsGuest(TestContext.Current.CancellationToken);
        await service.LoginAsGuest(TestContext.Current.CancellationToken);

        Assert.Equal(GuestRefusalReason.Full, first.Refusal?.Refusal);
        using var use = _store.TryUse(existing);
        Assert.NotNull(use);
        Assert.Single(_refusalLog.Invocations, x => x.Method.Name == nameof(ILogger.Log));
    }

    [Fact]
    public async Task Full_WithAnExpiredSession_AdmitsWithoutWaitingForTheSweep()
    {
        var existing = _store.TryReserve().GuestUserId!.Value;
        _store.Activate(existing);
        _clock.Now += GuestSessionStore.SessionLifetime;

        var result = await CreateService().LoginAsGuest(TestContext.Current.CancellationToken);

        // Admitted and then failed by the stub seeder, not refused.
        Assert.Null(result.Refusal);
        Assert.True(_seededGuestId < existing);
    }
}