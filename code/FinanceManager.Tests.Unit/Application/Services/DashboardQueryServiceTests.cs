using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class DashboardQueryServiceTests
{
    private const int _userId = 1;
    private readonly DateTime _start = new(2024, 1, 1);
    private readonly DateTime _end = new(2024, 2, 1);

    private readonly Mock<INetWorthService> _netWorthService = new();
    private readonly Mock<ILabelsValueService> _labelsValueService = new();
    private readonly Mock<IBalanceService> _balanceService = new();
    private readonly Mock<IAssetsService> _assetsService = new();
    private readonly Mock<ILiabilitiesService> _liabilitiesService = new();
    private readonly Mock<IExpenseDistributionService> _expenseDistributionService = new();
    private readonly Mock<ICurrencyRepository> _currencyRepository = new();
    private readonly DashboardQueryService _service;

    public DashboardQueryServiceTests()
    {
        _service = new DashboardQueryService(
            _netWorthService.Object,
            _labelsValueService.Object,
            _balanceService.Object,
            _assetsService.Object,
            _liabilitiesService.Object,
            _expenseDistributionService.Object,
            _currencyRepository.Object);
    }

    [Fact]
    public async Task GetOverview_ComposesAllFirstPaintData()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var currency = DefaultCurrency.PLN;
        _currencyRepository.Setup(r => r.GetCurrency(currency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(currency);

        var netWorth = new List<TimeSeriesModel>
        {
            new(_end, 200),
            new(_start, 100),
        };
        _netWorthService.Setup(s => s.GetNetWorthSeries(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
            .Callback<int, Currency, DateTime, DateTime, ISet<string>, CancellationToken>((_, _, _, _, codes, _) => codes.Add("GBP"))
            .ReturnsAsync(netWorth);
        _balanceService.Setup(s => s.GetNetCashFlow(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), ct))
            .Callback<int, Currency, DateTime, DateTime, ISet<string>, CancellationToken>((_, _, _, _, codes, _) => codes.UnionWith(["USD", "EUR", "USD"]))
            .ReturnsAsync([new(_start, 50)]);
        _balanceService.Setup(s => s.GetClosingBalance(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
            .Callback<int, Currency, DateTime, DateTime, ISet<string>, CancellationToken>((_, _, _, _, codes, _) => codes.Add("CHF"))
            .ReturnsAsync([new(_start, 75)]);
        _liabilitiesService.Setup(s => s.GetEndLiabilitiesPerType(_userId, _start, _end)).Returns(new[] { new NameValueResult("Mortgage", -1000) }.ToAsyncEnumerable());
        _liabilitiesService.Setup(s => s.GetEndLiabilitiesPerPosition(_userId, _start, _end)).Returns(new[] { new NameValueResult("Bank A", -1000) }.ToAsyncEnumerable());
        _labelsValueService.Setup(s => s.GetLabelsValue(_userId, currency, _end, It.IsAny<ISet<string>>(), ct))
            .Callback<int, Currency, DateTime, ISet<string>, CancellationToken>((_, _, _, codes, _) => codes.Add("USD"))
            .ReturnsAsync([new("Rent", 5000, 7)]);
        _assetsService.Setup(s => s.GetEndAssetsDistribution(_userId, currency, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetsDistributionResult([new("Cash", 3000)], [new("Bank A", 3000)]));
        _expenseDistributionService.Setup(s => s.GetExpenseDistribution(_userId, currency, _start, _end, ct)).ReturnsAsync([new("Food", 400)]);

        // Act
        var result = await _service.GetOverview(_userId, currency.Id, _start, _end, ct);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(_userId, result.UserId);
        Assert.Equal(currency.Id, result.CurrencyId);
        Assert.Equal(_start, result.StartDate);
        Assert.Equal(_end, result.EndDate);

        // Net worth dictionary is projected and ordered ascending by date.
        Assert.Equal([_start, _end], result.NetWorthSeries.Select(x => x.DateTime));
        Assert.Equal([100, 200], result.NetWorthSeries.Select(x => x.Value));

        Assert.Single(result.NetCashFlowSeries);
        Assert.Equal(["EUR", "USD"], result.NetCashFlowSkippedCurrencies);
        Assert.Single(result.ClosingBalanceSeries);
        Assert.Equal(["GBP"], result.NetWorthSkippedCurrencies);
        Assert.Equal(["CHF"], result.ClosingBalanceSkippedCurrencies);
        Assert.Single(result.LiabilitiesPerType);
        Assert.Single(result.LiabilitiesPerPosition);
        Assert.Equal(7, Assert.Single(result.LabelsValue).LabelId);
        Assert.Equal(["USD"], result.LabelsSkippedCurrencies);
        Assert.Single(result.AssetsPerType);
        Assert.Single(result.AssetsPerPosition);
        Assert.Single(result.ExpenseDistribution);
        Assert.Equal("Rent", result.LabelsValue[0].Name);
        Assert.Equal("Food", result.ExpenseDistribution[0].Name);
    }

    [Fact]
    public async Task CachedOverview_CancelingOneCallerKeepsSharedExpenseReadAlive()
    {
        var currency = DefaultCurrency.PLN;
        var testToken = TestContext.Current.CancellationToken;
        using var firstCaller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var expensesStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completeExpenses = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _currencyRepository.Setup(x => x.GetCurrency(currency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(currency);
        _netWorthService.Setup(x => x.GetNetWorthSeries(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _liabilitiesService.Setup(x => x.GetEndLiabilitiesPerType(_userId, _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        _liabilitiesService.Setup(x => x.GetEndLiabilitiesPerPosition(_userId, _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        _assetsService.Setup(x => x.GetEndAssetsDistribution(_userId, currency, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetsDistributionResult([], []));
        _expenseDistributionService.Setup(x => x.GetExpenseDistribution(_userId, currency, _start, _end, It.IsAny<CancellationToken>()))
            .Returns(async (int _, Currency _, DateTime _, DateTime _, CancellationToken token) =>
            {
                expensesStarted.SetResult();
                await completeExpenses.Task.WaitAsync(token);
                return [new("Food", 400)];
            });

        var services = new ServiceCollection();
        services.AddHybridCache();
        services.AddScoped<DashboardQueryService>(_ => _service);
        services.AddScoped<CachingDashboardQueryService>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var cached = scope.ServiceProvider.GetRequiredService<CachingDashboardQueryService>();

        var first = cached.GetOverview(_userId, currency.Id, _start, _end, firstCaller.Token);
        await expensesStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        var second = cached.GetOverview(_userId, currency.Id, _start, _end, testToken);
        firstCaller.Cancel();
        completeExpenses.SetResult();

        var firstFailure = await Record.ExceptionAsync(() => first.WaitAsync(TimeSpan.FromSeconds(5), testToken));
        Assert.True(firstFailure is null or OperationCanceledException);
        var result = await second.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        Assert.Equal("Food", Assert.Single(result!.ExpenseDistribution).Name);
        _expenseDistributionService.Verify(x => x.GetExpenseDistribution(_userId, currency, _start, _end,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CachedOverview_RevaluesOnlyDistribution_WithoutMutatingCache_AndRetainsInvalidation()
    {
        var currency = DefaultCurrency.PLN;
        var value = 300m;
        var fail = false;
        _currencyRepository.Setup(r => r.GetCurrency(currency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(currency);
        _netWorthService.Setup(x => x.GetNetWorthSeries(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _balanceService.Setup(x => x.GetNetCashFlow(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
            .Callback<int, Currency, DateTime, DateTime, ISet<string>, CancellationToken>((_, _, _, _, codes, _) => codes.Add("CHF"))
            .ReturnsAsync([]);
        _liabilitiesService.Setup(x => x.GetEndLiabilitiesPerType(_userId, _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        _liabilitiesService.Setup(x => x.GetEndLiabilitiesPerPosition(_userId, _start, _end)).Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        _assetsService.Setup(x => x.GetEndAssetsDistribution(_userId, currency, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => fail ? throw new InvalidOperationException("valuation failed")
                : new AssetsDistributionResult([new("Stock", value)], [new("Investment", value)]));
        var services = new ServiceCollection();
        services.AddHybridCache();
        services.AddScoped<DashboardQueryService>(_ => _service);
        using var provider = services.BuildServiceProvider();
        var cache = provider.GetRequiredService<HybridCache>();
        var cached = new CachingDashboardQueryService(_service, cache, provider.GetRequiredService<IServiceScopeFactory>());
        var ct = TestContext.Current.CancellationToken;

        var initial = await cached.GetOverview(_userId, currency.Id, _start, _end, ct);
        value = 420m;
        var refreshed = await cached.GetOverview(_userId, currency.Id, _start, _end, ct);
        Assert.Equal(300m, Assert.Single(initial!.AssetsPerType).Value);
        Assert.Equal(420m, Assert.Single(refreshed!.AssetsPerType).Value);
        Assert.Equal(["CHF"], refreshed.NetCashFlowSkippedCurrencies);
        Assert.Equal(420m, Assert.Single(refreshed.AssetsPerPosition).Value);
        _assetsService.Verify(x => x.GetEndAssetsDistribution(_userId, currency, _end, It.IsAny<CancellationToken>()), Times.Exactly(2));
        _assetsService.Verify(x => x.GetEndAssetsPerType(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>()), Times.Never);
        _assetsService.Verify(x => x.GetEndAssetsPerPosition(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>()), Times.Never);
        _netWorthService.Verify(x => x.GetNetWorthSeries(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()), Times.Once);

        fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => cached.GetOverview(_userId, currency.Id, _start, _end, ct));
        fail = false;
        value = 450m;
        var recovered = await cached.GetOverview(_userId, currency.Id, _start, _end, ct);
        Assert.Equal(450m, Assert.Single(recovered!.AssetsPerType).Value);
        Assert.Equal(300m, Assert.Single(initial.AssetsPerType).Value);

        await new CacheInvalidator(cache).InvalidateUser(_userId, ct);
        await cached.GetOverview(_userId, currency.Id, _start, _end, ct);
        _netWorthService.Verify(x => x.GetNetWorthSeries(_userId, currency, _start, _end, It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetOverview_ReturnsNull_WhenCurrencyNotFound()
    {
        // Arrange
        _currencyRepository.Setup(r => r.GetCurrency(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((Currency?)null);

        // Act
        var result = await _service.GetOverview(_userId, 999, _start, _end, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result);
        _netWorthService.Verify(s => s.GetNetWorthSeries(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}