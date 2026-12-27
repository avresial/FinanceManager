using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Api.Features.Identity.Services;
using FinanceManager.Application.Identity.Seeders;
using FinanceManager.Application.Insights.Seeders;
using FinanceManager.Application.Labels.Seeders;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Application.Transactions.Bonds.Seeders;
using FinanceManager.Application.Transactions.Cash.Seeders;
using FinanceManager.Application.Transactions.Investments.Seeders;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Insights.Repositories;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Runtime.CompilerServices;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Collection("Api")]
[Trait("Category", "Unit")]
public sealed class GuestLoginServiceTests : IDisposable
{
    private readonly FakeClock _clock = new();
    private readonly InMemoryDatabaseRoot _root = new();
    private TimeProvider _preparationClock = TimeProvider.System;
    private readonly Mock<ILogger<GuestRefusalRecorder>> _refusalLog = new();
    private readonly IOptions<GuestSessionOptions> _options = Options.Create(new GuestSessionOptions
    {
        MaxActiveSessions = 1,
        MaxConcurrentPreparations = 1,
        PreparationWaitSeconds = 0,
    });
    private readonly GuestSessionStore _store;
    private readonly GuestPreparationGate _gate;
    private int _seededGuestId;
    private Func<GuestAccountSeeder>? _seeder;

    public GuestLoginServiceTests()
    {
        _store = new GuestSessionStore(_options, Options.Create(new JwtAuthOptions { TokenValidityMins = 15 }), _clock);
        _gate = new GuestPreparationGate(_options);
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
            if (_seeder is not null) return _seeder();

            WritePartialData();
            throw new InvalidOperationException("seeding failed");
        });

        return new GuestLoginService(_store, _gate,
            new GuestSessionReleaser(_store, _root, NullLogger<GuestSessionReleaser>.Instance),
            new GuestRefusalRecorder(_clock, _refusalLog.Object),
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new JwtTokenGenerator(Options.Create(new JwtAuthOptions { Key = new string('k', 64), TokenValidityMins = 15 })),
            _preparationClock, NullLogger<GuestLoginService>.Instance);
    }

    private void WritePartialData()
    {
        using var database = Database(_seededGuestId);
        database.NewVisits.Add(new() { DateTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), VisitsCount = 1 });
        database.SaveChanges();
    }

    // The real seeder over stubbed repositories: it writes a row, then runs the given step as its next awaited one,
    // which is interrupted only through the token the service handed to the seeding.
    private GuestAccountSeeder CreateSeeder(Func<CancellationToken, Task> nextStep)
    {
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.AddUserWithId(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PricingLevel>(),
                It.IsAny<UserRole>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback(WritePartialData)
            .ReturnsAsync(true);
        var bonds = new Mock<IBondDetailsRepository>();
        bonds.Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken token) => Read(nextStep, token));
        var labels = Mock.Of<IFinancialLabelsRepository>();
        var clock = Mock.Of<IDateTimeProvider>(x => x.UtcNow == new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));

        return new GuestAccountSeeder(users.Object,
            new FinancialLabelSeeder(labels, NullLogger<FinancialLabelSeeder>.Instance),
            new BondDetailsSeeder(bonds.Object, Mock.Of<ICurrencyRepository>(), NullLogger<BondDetailsSeeder>.Instance),
            new CashEntrySeeder(Mock.Of<ICashTransactionReader>(), Mock.Of<ITransactionEntryRepository<CashEntry>>(), labels,
                NullLogger<CashEntrySeeder>.Instance),
            new InvestmentTransactionSeeder(Mock.Of<IAssetRepository>(), Mock.Of<IAssetListingRepository>(),
                Mock.Of<IMarketDataSymbolRepository>(), Mock.Of<IPriceQuoteRepository>(), Mock.Of<IInvestmentTransactionRepository>(),
                NullLogger<InvestmentTransactionSeeder>.Instance),
            new BondEntrySeeder(Mock.Of<IBondTransactionReader>(), Mock.Of<ITransactionEntryRepository<BondEntry>>(), bonds.Object,
                NullLogger<BondEntrySeeder>.Instance),
            new FinancialInsightsSeeder(Mock.Of<IFinancialInsightsRepository>(), users.Object, Mock.Of<IConfiguration>(),
                NullLogger<FinancialInsightsSeeder>.Instance),
            clock, NullLogger<GuestAccountSeeder>.Instance);
    }

    private static async IAsyncEnumerable<BondDetails> Read(Func<CancellationToken, Task> step,
        [EnumeratorCancellation] CancellationToken token)
    {
        await step(token);
        yield break;
    }

    private async Task AssertNothingLeft()
    {
        // The only preparation slot is free again; with no wait allowed a leaked one would be refused.
        Assert.True(await _gate.TryEnter(TestContext.Current.CancellationToken));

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
        _seeder = () => CreateSeeder(async token =>
        {
            await Task.Yield();
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().LoginAsGuest(cancellation.Token));

        await AssertNothingLeft();
    }

    [Fact]
    public async Task StuckSeeding_IsAbandonedAndGivesThePlaceBack()
    {
        // The preparation deadline is due at once on this clock, while the visitor stays connected.
        _preparationClock = new ImmediateTimers();
        var abandoned = false;
        _seeder = () => CreateSeeder(async token =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token);
            }
            catch (OperationCanceledException)
            {
                abandoned = true;
                throw;
            }
        });

        var result = await CreateService().LoginAsGuest(TestContext.Current.CancellationToken);

        Assert.True(abandoned);
        Assert.Null(result.Token);
        Assert.Null(result.Refusal);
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
    public async Task Full_RefusesKeepsTheExistingSessionAndLogsOncePerEpisode()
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

        _clock.Now += TimeSpan.FromMinutes(5);
        await service.LoginAsGuest(TestContext.Current.CancellationToken);

        Assert.Equal(2, _refusalLog.Invocations.Count(x => x.Method.Name == nameof(ILogger.Log)));
    }

    [Fact]
    public async Task Full_WithAnExpiredSession_AdmitsWithoutWaitingForTheSweep()
    {
        var existing = _store.TryReserve().GuestUserId!.Value;
        _store.Activate(existing);
        _clock.Now += TimeSpan.FromMinutes(20);

        var result = await CreateService().LoginAsGuest(TestContext.Current.CancellationToken);

        // Admitted and then failed by the stub seeder, not refused.
        Assert.Null(result.Refusal);
        Assert.True(_seededGuestId < existing);
    }
}