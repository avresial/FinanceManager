using FinanceManager.Api.Features.Identity.Guest;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Api.Features.Identity.Guest;

[Collection("Api")]
[Trait("Category", "Unit")]
public class GuestSessionCleanupServiceTests
{
    [Fact]
    public async Task Sweeps_AtStartAndOnEveryTick_AndSurvivesAFailedSweep()
    {
        var sweeps = 0;
        var store = new Mock<IGuestSessionStore>();
        store.Setup(x => x.GetExpired()).Returns(() =>
            Interlocked.Increment(ref sweeps) == 1 ? throw new InvalidOperationException("sweep failed") : []);
        var clock = new ManualTimers();
        using var service = new GuestSessionCleanupService(
            new GuestSessionReleaser(store.Object, new(), NullLogger<GuestSessionReleaser>.Instance),
            clock, NullLogger<GuestSessionCleanupService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await Reached(1);
        clock.Tick();
        await Reached(2);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMinutes(5), clock.Period);

        async Task Reached(int count)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (Volatile.Read(ref sweeps) < count)
                await Task.Delay(10, deadline.Token);
        }
    }
}