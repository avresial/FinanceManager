using FinanceManager.Api.Features.Identity.Guest;
using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Collections.Concurrent;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public class CachingDashboardQueryServiceTests
{
    private const int _guest = 10;
    private const int _otherUser = 20;
    private static readonly Currency _currency = DefaultCurrency.PLN;
    private static readonly DateTime _start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddMonths(1);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EitherCallerCanCancel_AndSurvivorPopulatesOnlyItsOwnCacheEntry(bool cancelStarter)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var reads = new DashboardReads();
        using var starterCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var joinerCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var starter = reads.Read(_guest, starterCancellation.Token);
        var fill = await reads.FirstFill.Task.WaitAsync(_timeout, ct);
        var joiner = reads.Read(_guest, joinerCancellation.Token);

        try
        {
            var other = await reads.Read(_otherUser, ct).WaitAsync(_timeout, ct);
            Assert.Equal(_otherUser, Assert.Single(other!.NetWorthSeries).Value);
            Assert.False(joiner.IsCompleted);
            var (cancellation, dropped) = cancelStarter ? (starterCancellation, starter) : (joinerCancellation, joiner);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dropped.WaitAsync(_timeout, ct));
            Assert.False(fill.Token.IsCancellationRequested);
            Assert.False(fill.Disposed.Task.IsCompleted);
        }
        finally
        {
            reads.Resume.TrySetResult();
        }

        var surviving = await (cancelStarter ? joiner : starter).WaitAsync(_timeout, ct);
        var hit = await reads.Read(_guest, ct).WaitAsync(_timeout, ct);
        Assert.Equal(_guest, Assert.Single(surviving!.NetWorthSeries).Value);
        Assert.Equal(_guest, Assert.Single(hit!.NetWorthSeries).Value);
        Assert.Equal(1, reads.FillCounts[_guest]);
        Assert.Equal(1, reads.FillCounts[_otherUser]);
        Assert.True(fill.Disposed.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task BothCallersCancel_SharedFillDisposesAndNextReadRebuilds()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var reads = new DashboardReads();
        using var starterCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var joinerCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var starter = reads.Read(_guest, starterCancellation.Token);
        var fill = await reads.FirstFill.Task.WaitAsync(_timeout, ct);
        var joiner = reads.Read(_guest, joinerCancellation.Token);

        starterCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starter.WaitAsync(_timeout, ct));
        Assert.False(fill.Token.IsCancellationRequested);
        joinerCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joiner.WaitAsync(_timeout, ct));
        await fill.Disposed.Task.WaitAsync(_timeout, ct);
        Assert.True(fill.Token.IsCancellationRequested);

        var next = await reads.Read(_guest, ct).WaitAsync(_timeout, ct);
        var hit = await reads.Read(_guest, ct).WaitAsync(_timeout, ct);
        Assert.Equal(_guest, Assert.Single(next!.NetWorthSeries).Value);
        Assert.Equal(_guest, Assert.Single(hit!.NetWorthSeries).Value);
        Assert.Equal(2, reads.FillCounts[_guest]);
    }

    private sealed class DashboardReads : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        public DashboardReads()
        {
            var services = new ServiceCollection();
            services.AddHybridCache();
            services.AddHttpContextAccessor();
            services.AddScoped<IGuestSessionAccessor, GuestSessionAccessor>();
            services.AddScoped<DashboardQueryService>(CreateQuery);
            services.AddScoped<FillScope>();
            services.AddScoped<IDashboardQueryService, CachingDashboardQueryService>();
            _provider = services.BuildServiceProvider(validateScopes: true);
        }

        public ConcurrentDictionary<int, int> FillCounts { get; } = new();
        public TaskCompletionSource<FillScope> FirstFill { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<DashboardOverviewDto?> Read(int userId, CancellationToken token)
        {
            await using var scope = _provider.CreateAsyncScope();
            if (userId == _guest)
                scope.ServiceProvider.GetRequiredService<IGuestSessionAccessor>().SetGuestUserId(userId);
            var query = scope.ServiceProvider.GetRequiredService<IDashboardQueryService>();
            return await query.GetOverview(userId, _currency.Id, _start, _end, token);
        }

        private DashboardQueryService CreateQuery(IServiceProvider services)
        {
            var lifetime = services.GetRequiredService<FillScope>();
            var guest = services.GetRequiredService<IGuestSessionAccessor>();
            var guestIdAtResolution = guest.GuestUserId;
            var currencies = new Mock<ICurrencyRepository>();
            currencies.Setup(x => x.GetCurrency(_currency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_currency);
            var worth = new Mock<INetWorthService>();
            worth.Setup(x => x.GetNetWorthSeries(It.IsAny<int>(), _currency, _start, _end,
                    It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
                .Returns(async (int userId, Currency _, DateTime start, DateTime _, ISet<string> _, CancellationToken token) =>
                {
                    var reads = FillCounts.AddOrUpdate(userId, 1, (_, count) => count + 1);
                    if (userId == _guest && reads == 1)
                    {
                        lifetime.Token = token;
                        FirstFill.SetResult(lifetime);
                        await Resume.Task.WaitAsync(_timeout, token);
                    }

                    Assert.False(lifetime.Disposed.Task.IsCompleted);
                    Assert.Equal(userId == _guest ? _guest : (int?)null, guest.GuestUserId);
                    Assert.Equal(guestIdAtResolution, guest.GuestUserId);
                    return new List<TimeSeriesModel> { new(start, userId) };
                });
            var liabilities = new Mock<ILiabilitiesService>();
            liabilities.Setup(x => x.GetEndLiabilitiesPerType(It.IsAny<int>(), _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
            liabilities.Setup(x => x.GetEndLiabilitiesPerPosition(It.IsAny<int>(), _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
            var assets = new Mock<IAssetsService>();
            assets.Setup(x => x.GetEndAssetsDistribution(It.IsAny<int>(), _currency, _end, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AssetsDistributionResult([], []));
            return new DashboardQueryService(worth.Object, Mock.Of<ILabelsValueService>(), Mock.Of<IBalanceService>(),
                assets.Object, liabilities.Object, Mock.Of<IExpenseDistributionService>(), currencies.Object);
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }

    private sealed class FillScope : IAsyncDisposable
    {
        public CancellationToken Token { get; set; }
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask DisposeAsync()
        {
            Disposed.SetResult();
            return ValueTask.CompletedTask;
        }
    }
}