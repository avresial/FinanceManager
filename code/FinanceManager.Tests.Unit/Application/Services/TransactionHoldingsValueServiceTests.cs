using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public class TransactionHoldingsValueServiceTests
{
    private const int _owner = 42;
    private static readonly DateTime _start = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 11, 3, 15, 0, 0, DateTimeKind.Utc);
    private static readonly AssetAppreciationGroup _usd = new("USD", 1_000m, 1_100m, 1, 0, 0);
    private static readonly AssetAppreciationGroup _eur = new("EUR", 40m, 50m, 1, 0, 0);

    private static readonly AssetListing _cspx = new() { Id = 1, Ticker = "CSPX", TradingCurrency = "USD" };
    private static readonly AssetListing _vwce = new() { Id = 2, Ticker = "VWCE", TradingCurrency = "EUR" };

    private readonly Mock<IAssetAppreciationService> _appreciation = new();
    private readonly Mock<IInvestmentValuationService> _valuation = new();
    private readonly Mock<IInvestmentCapitalSeriesService> _capital = new();
    private readonly Mock<IInvestmentBenchmarkService> _benchmark = new();
    private readonly Mock<ICurrencyRepository> _currencies = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly Mock<IInvestmentTransactionRepository> _trades = new();

    public TransactionHoldingsValueServiceTests()
    {
        _currencies.Setup(r => r.GetByCode("USD", It.IsAny<CancellationToken>())).ReturnsAsync(new Currency(2, "USD", "$"));
        HeldInRange(_cspx);
        _users.Setup(r => r.GetUser(_owner)).ReturnsAsync(new User { UserId = _owner, Login = "owner", CreationDate = _start });
        _valuation.Setup(s => s.GetUserValueSeriesAsync(_owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal> { [_start] = 0m, [_start.AddDays(1)] = 1_050m, [_start.AddDays(2)] = 1_100m });
        _capital.Setup(s => s.GetCapitalSeriesAsync(_owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal> { [_start] = 0m, [_start.AddDays(1)] = 1_000m });
        _benchmark.Setup(s => s.GetBenchmarkSeriesAsync(It.IsAny<long?>(), _owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvestmentBenchmarkSeries(new Dictionary<DateTime, decimal> { [_start.AddDays(1)] = 1_000m, [_start.AddDays(2)] = 1_010m }));
        TradedBeforeTheRange();
    }

    [Fact]
    public async Task OneCurrency_ReturnsItsGroupAndAlignedValueCapitalAndDefaultBenchmark()
    {
        Holding(_usd);

        var result = await ReadAsync([]);

        Assert.Equal(new AssetAppreciationGroupDto("USD", 1_000m, 1_100m, 1, 0, 0), Assert.Single(result.Groups));
        Assert.Equal(TransactionHoldingsValueService.DefaultBenchmarkName, result.BenchmarkName);
        Assert.Equal(
            [new HoldingsValuePointDto(_start.AddDays(1), 1_050m, 1_000m, 1_000m), new(_start.AddDays(2), 1_100m, 1_000m, 1_010m)],
            Assert.Single(result.Series).Points);
        _benchmark.Verify(s => s.GetBenchmarkSeriesAsync(null, _owner, It.Is<Currency>(c => c.Id == 2), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task UnavailableBenchmark_KeepsTheChartAndSaysWhy()
    {
        Holding(_usd);
        _benchmark.Setup(s => s.GetBenchmarkSeriesAsync(It.IsAny<long?>(), _owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(InvestmentBenchmarkSeries.Unavailable("Too short."));

        var series = Assert.Single((await ReadAsync([])).Series);

        Assert.Equal("Too short.", series.BenchmarkUnavailable);
        Assert.NotEmpty(series.Points);
        Assert.All(series.Points, point => Assert.Null(point.Benchmark));
    }

    [Fact]
    public async Task Benchmark_CountsListingsSoldBeforeTheRange_SoItsFirstPurchaseIsTheSameInEveryRange()
    {
        Holding(_usd);
        TradedBeforeTheRange(5);
        _listings.Setup(r => r.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([_cspx, new AssetListing { Id = 5, Ticker = "OLD", TradingCurrency = "USD" }]);

        await ReadAsync([]);

        _benchmark.Verify(s => s.GetBenchmarkSeriesAsync(null, _owner, It.IsAny<Currency>(), _start, _end,
            It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new long[] { 1, 5 })), It.IsAny<CancellationToken>()), Times.Once);
        _capital.Verify(s => s.GetCapitalSeriesAsync(_owner, It.IsAny<Currency>(), _start, _end,
            It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new long[] { 1 })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ACurrencySoldOutBeforeTheRange_HasNoRowOrChart()
    {
        Holding(_usd);
        TradedBeforeTheRange(2);
        _listings.Setup(r => r.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>())).ReturnsAsync([_cspx, _vwce]);

        var result = await ReadAsync([]);

        Assert.Equal("USD", Assert.Single(result.Groups).Currency);
        Assert.Equal("USD", Assert.Single(result.Series).Currency);
    }

    [Fact]
    public async Task PreferredBenchmark_IsNamedAfterItsTicker()
    {
        Holding(_usd);
        _users.Setup(r => r.GetUser(_owner)).ReturnsAsync(new User { UserId = _owner, Login = "owner", CreationDate = _start, PreferredBenchmarkListingId = 9 });
        _listings.Setup(r => r.Get(9, It.IsAny<CancellationToken>())).ReturnsAsync(new AssetListing { Id = 9, Ticker = "VWCE" });

        var result = await ReadAsync([]);

        Assert.Equal("VWCE", result.BenchmarkName);
        _benchmark.Verify(s => s.GetBenchmarkSeriesAsync(9, _owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task MissingPreferredListing_FallsBackToTheDefaultBenchmark()
    {
        Holding(_usd);
        _users.Setup(r => r.GetUser(_owner)).ReturnsAsync(new User { UserId = _owner, Login = "owner", CreationDate = _start, PreferredBenchmarkListingId = 9 });

        var result = await ReadAsync([]);

        Assert.Equal(TransactionHoldingsValueService.DefaultBenchmarkName, result.BenchmarkName);
        _benchmark.Verify(s => s.GetBenchmarkSeriesAsync(null, _owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task SeveralCurrencies_ChartEachFromItsOwnListingsOnly()
    {
        Holding(_eur, _usd);
        HeldInRange(_cspx, _vwce);

        var result = await ReadAsync([]);

        Assert.Equal(["EUR", "USD"], result.Groups.Select(g => g.Currency));
        Assert.Equal(["EUR", "USD"], result.Series.Select(s => s.Currency));
        VerifyChartedOnly("EUR", 2);
        VerifyChartedOnly("USD", 1);
    }

    [Fact]
    public async Task OneSelectedCurrencyWithOthersHeld_ChartsOnlyThatCurrency()
    {
        Holding(_eur, _usd);
        HeldInRange(_cspx, _vwce);

        var result = await ReadAsync(["usd"]);

        Assert.Equal("USD", Assert.Single(result.Groups).Currency);
        Assert.Equal("USD", Assert.Single(result.Series).Currency);
        VerifyChartedOnly("USD", 1);
        _valuation.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UnknownDenomination_StaysVisibleAndOutOfTheCharts()
    {
        Holding(new AssetAppreciationGroup(null, 0m, 0m, 0, 1, 0), _usd);
        HeldInRange(_cspx, new AssetListing { Id = 3, Ticker = "ODD", TradingCurrency = null! });

        var result = await ReadAsync(["USD"]);

        Assert.Equal([null, "USD"], result.Groups.Select(g => g.Currency));
        Assert.Equal("USD", Assert.Single(result.Series).Currency);
        VerifyChartedOnly("USD", 1);
    }

    [Fact]
    public async Task OpenPositionsWithoutAnyPrice_HaveNoChart()
    {
        Holding(new AssetAppreciationGroup("USD", 0m, 0m, 0, 1, 0));

        var result = await ReadAsync([]);

        Assert.Single(result.Groups);
        Assert.Empty(result.Series);
        _valuation.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SelectionWithoutTheHeldCurrency_ReturnsNothing()
    {
        Holding(_usd);

        var result = await ReadAsync(["PLN"]);

        Assert.Empty(result.Groups);
        Assert.Empty(result.Series);
    }

    [Fact]
    public async Task CurrencySoldOutDuringTheRange_KeepsItsChartAndAnEmptyGroup()
    {
        Holding(_usd);
        HeldInRange(_cspx, _vwce);

        var result = await ReadAsync([]);

        Assert.Equal(new AssetAppreciationGroupDto("EUR", 0m, 0m, 0, 0, 0), result.Groups[0]);
        Assert.Equal(["EUR", "USD"], result.Series.Select(s => s.Currency));
    }

    [Fact]
    public async Task MinorQuoteUnitListing_CountsAsItsMajorCurrency()
    {
        var gbp = new AssetAppreciationGroup("GBP", 10m, 12m, 1, 0, 0);
        Holding(gbp);
        HeldInRange(new AssetListing { Id = 1, Ticker = "VUSA", TradingCurrency = "GBX" });
        _valuation.Setup(s => s.GetUserValueSeriesAsync(_owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal> { [_start] = 12m });

        var result = await ReadAsync([]);

        Assert.Equal("GBP", Assert.Single(result.Groups).Currency);
        Assert.Equal("GBP", Assert.Single(result.Series).Currency);
    }

    [Fact]
    public async Task FutureRangeEnd_ReadsEverythingUpToNowAndCarriesTheLastPointToTheEnd()
    {
        Holding(_usd);
        using var now = DashboardReadCutoff.Enter(_end);

        var result = await CreateService().GetAsync(_owner, TransactionKind.Investment,
            new TransactionLogQuery(_start, _end.AddDays(30), Kinds: [TransactionKind.Investment]), CancellationToken.None);

        // The mocks answer only for the cutoff, so a read past it would leave the groups or the series empty.
        Assert.Single(result.Groups);
        Assert.Equal(new HoldingsValuePointDto(_end.AddDays(30).Date, 1_100m, 1_000m, 1_010m), Assert.Single(result.Series).Points[^1]);
        _valuation.Verify(s => s.GetUserValueSeriesAsync(_owner, It.IsAny<Currency>(), _start, _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task CashKind_IsRejected() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CreateService().GetAsync(_owner, TransactionKind.Cash,
            new TransactionLogQuery(_start, _end), CancellationToken.None));

    // Value, capital and benchmark must all be read for the currency's own listing, or the lines would not be comparable.
    private void VerifyChartedOnly(string currency, long listingId)
    {
        _valuation.Verify(s => s.GetUserValueSeriesAsync(_owner, It.Is<Currency>(c => c.ShortName == currency), _start, _end,
            It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new[] { listingId })), It.IsAny<CancellationToken>()), Times.Once);
        _capital.Verify(s => s.GetCapitalSeriesAsync(_owner, It.Is<Currency>(c => c.ShortName == currency), _start, _end,
            It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new[] { listingId })), It.IsAny<CancellationToken>()), Times.Once);
        _benchmark.Verify(s => s.GetBenchmarkSeriesAsync(It.IsAny<long?>(), _owner, It.Is<Currency>(c => c.ShortName == currency), _start, _end,
            It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new[] { listingId })), It.IsAny<CancellationToken>()), Times.Once);
    }

    private void Holding(params AssetAppreciationGroup[] groups) =>
        _appreciation.Setup(s => s.GetByCurrencyAsync(_owner, TransactionKind.Investment, _end, It.Is<IReadOnlySet<string>>(set => set.Count == 0), It.IsAny<CancellationToken>()))
            .ReturnsAsync(groups);

    // The listings with an opening position or a trade in the range: the first is held, the rest were traded in the window.
    private void HeldInRange(params AssetListing[] held)
    {
        _trades.Setup(r => r.GetValuationInputsByUser(_owner, DateOnly.FromDateTime(_start), DateOnly.FromDateTime(_end), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs(
                [new(held[0].Id, 1m)],
                [.. held.Skip(1).Select(listing => new IInvestmentTransactionRepository.UserValuationTradeInput(listing.Id, DateOnly.FromDateTime(_start), 0m))]));
        _listings.Setup(r => r.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>())).ReturnsAsync(held);
    }

    private void TradedBeforeTheRange(params long[] listingIds) =>
        _trades.Setup(r => r.GetCapitalFlowInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. listingIds.Select(id => new IInvestmentTransactionRepository.UserCapitalFlowInput(
                id, id, DateOnly.FromDateTime(_start.AddDays(-30)), InvestmentTransactionType.Buy, 1m, 1m, null, "USD"))]);

    private Task<TransactionHoldingsValueDto> ReadAsync(string[] currencies) =>
        CreateService().GetAsync(_owner, TransactionKind.Investment,
            new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Investment], Currencies: currencies), CancellationToken.None);

    private TransactionHoldingsValueService CreateService() => new(_appreciation.Object, [], [], Mock.Of<IBondTransactionReader>(),
        new BondDashboardContext(Mock.Of<IBondDetailsRepository>()), _trades.Object, _valuation.Object, _capital.Object,
        _benchmark.Object, _currencies.Object, _users.Object, _listings.Object);
}