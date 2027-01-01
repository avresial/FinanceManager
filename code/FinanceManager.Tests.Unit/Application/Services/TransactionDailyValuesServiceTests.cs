using FinanceManager.Application.Dashboard;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class TransactionDailyValuesServiceTests
{
    private const int _owner = 42;
    private const int _pln = 0, _usd = 1, _eur = 2;
    private static readonly DateTime _start = new(2024, 3, 4, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddDays(3).AddTicks(-1);
    private static readonly Currency _euro = new(_eur, "EUR", "€");

    private readonly InMemoryOwnerLedger _cash = new();
    private readonly InMemoryOwnerLedger _bonds = new();
    private readonly Mock<IBondDetailsRepository> _bondDetails = new();
    private readonly Mock<IInvestmentTransactionRepository> _trades = new();
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly Mock<IInvestmentValuationService> _valuation = new();
    private readonly Mock<IInvestmentCapitalSeriesService> _capital = new();
    private readonly Mock<IInvestmentBenchmarkService> _benchmark = new();
    private readonly Mock<IAssetAppreciationService> _appreciation = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly List<(string From, string To, DateTime Start, DateTime End)> _rateLoads = [];

    public TransactionDailyValuesServiceTests()
    {
        PreferredCurrency(_pln);
        _trades.Setup(r => r.GetValuationInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs([], []));
        _valuation.Setup(s => s.GetDailyValuesAsync(_owner, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _trades.Setup(r => r.GetCapitalFlowInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _appreciation.Setup(s => s.GetByCurrencyAsync(_owner, It.IsAny<TransactionKind>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlySet<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        SetBonds();
        Rates("USD", "PLN");
        Rates("EUR", "PLN");
    }

    [Fact]
    public async Task Cash_IsCarriedForward_AndTheOpeningIsTheEndOfTheDayBefore()
    {
        _cash.Add(_pln, _start.AddDays(-30), 100m).Add(_pln, _start.AddTicks(-1), 5m).Add(_pln, _start.AddDays(1).AddHours(23), -20m);

        var result = await ReadAsync();

        Assert.Equal(new TransactionDailyValuePointDto(_start.AddDays(-1), 105m, 0m, 0m, 0m), result.Opening);
        Assert.Equal([105m, 85m, 85m], result.Points.Select(point => point.Cash));
        Assert.Equal([_start, _start.AddDays(1), _start.AddDays(2)], result.Points.Select(point => point.Date));
        Assert.Equal([TransactionKindDto.Cash], result.Kinds);
    }

    [Fact]
    public async Task SeveralCurrencies_ConvertEveryPartAtEachDaysRate_AndTheTotalIsTheSumOfItsParts()
    {
        _cash.Add(_pln, _start.AddDays(-9), 100m).Add(_usd, _start.AddDays(-9), -10.005m).Add(_eur, _start.AddDays(-9), 1m);
        _bonds.Add(1, _start.AddDays(1), 2m);
        SetBonds(CreateBond(1, 50m, DefaultCurrency.USD));
        Holdings(("SPY", "USD", [null, null, 3m, 4m]));
        Rates("USD", "PLN", (_start.AddDays(-1), 4m), (_start.AddDays(1), 5m));
        Rates("EUR", "PLN", (_start.AddDays(-3), 4.3m));

        var result = await ReadAsync();

        Assert.Equal("PLN", result.Currency);
        Assert.Equal(["EUR", "USD"], result.ConvertedCurrencies);
        Assert.Equal([TransactionKindDto.Cash, TransactionKindDto.Bond, TransactionKindDto.Investment], result.Kinds);
        // The last known rate stands on days without one.
        Assert.Equal(
            [new(_start.AddDays(-1), 104.3m, -40.02m, 0m, 0m), new(_start, 104.3m, -40.02m, 0m, 0m),
             new(_start.AddDays(1), 104.3m, -50.02m, 500m, 15m), new TransactionDailyValuePointDto(_start.AddDays(2), 104.3m, -50.02m, 500m, 20m)],
            result.Points.Prepend(result.Opening!));
        Assert.All(result.Points, point => Assert.Equal(point.Cash + point.CashOwed + point.Bonds + point.Investments, point.Total));
    }

    [Fact]
    public async Task Rates_AreLoadedOncePerCurrencyPairForAllParts_WithTheWeekBeforeTheFirstValue()
    {
        _cash.Add(_usd, _start.AddDays(-9), 10m).Add(_eur, _start.AddDays(-9), -1m);
        _bonds.Add(1, _start.AddDays(-9), 2m);
        SetBonds(CreateBond(1, 50m, DefaultCurrency.USD));
        Holdings(("SPY", "USD", [1m, 1m, 1m, 1m]));
        Rates("USD", "PLN", (_start.AddDays(-5), 4m));
        Rates("EUR", "PLN", (_start.AddDays(-5), 4m));

        await ReadAsync();

        Assert.Equal([("EUR", "PLN", _start.AddDays(-8), _end.Date), ("USD", "PLN", _start.AddDays(-8), _end.Date)], _rateLoads.Order());
    }

    [Fact]
    public async Task LaterRate_IsNeverUsedForAnEarlierDay()
    {
        _cash.Add(_pln, _start.AddDays(-9), 100m).Add(_usd, _start.AddDays(-9), -10m);
        Rates("USD", "PLN", (_start.AddDays(1), 4m));

        var result = await ReadAsync();

        Assert.Equal([null, null, -40m, -40m], result.Points.Prepend(result.Opening!).Select(point => point.CashOwed));
        Assert.Equal([100m, 100m, 60m, 60m], result.Points.Prepend(result.Opening!).Select(point => point.Total));
        Assert.Equal([true, true, false, false], result.Points.Prepend(result.Opening!).Select(point => point.IsPartial));
        Assert.Equal(["USD"], result.MissingCurrencies);
        Assert.Equal(["USD"], result.ConvertedCurrencies);
    }

    [Fact]
    public async Task CurrencyWithoutARate_IsLeftOutAndNamed()
    {
        _cash.Add(_pln, _start.AddDays(-9), 100m).Add(_usd, _start.AddDays(-9), 10m);

        var result = await ReadAsync();

        Assert.All(result.Points, point => Assert.Equal((100m, true), (point.Total, point.IsPartial)));
        Assert.Equal(["USD"], result.MissingCurrencies);
        Assert.Empty(result.ConvertedCurrencies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneCurrency_PickedOrTheOnlyOneHeld_KeepsOriginalAmounts(bool picked)
    {
        _cash.Add(_usd, _start.AddDays(-9), 10m);
        if (picked) _cash.Add(_pln, _start.AddDays(-9), 100m);

        var result = await ReadAsync(currencies: picked ? ["USD"] : []);

        Assert.Equal("USD", result.Currency);
        Assert.Empty(result.ConvertedCurrencies);
        Assert.All(result.Points, point => Assert.Equal(10m, point.Total));
        Assert.Empty(_rateLoads);
    }

    [Fact]
    public async Task SeveralCurrencies_UseTheOwnersMainCurrency()
    {
        PreferredCurrency(_eur);
        _cash.Add(_pln, _start.AddDays(-9), 100m).Add(_eur, _start.AddDays(-9), 1m);
        Rates("PLN", "EUR", (_start.AddDays(-1), 0.25m));

        var result = await ReadAsync();

        Assert.Equal("EUR", result.Currency);
        Assert.All(result.Points, point => Assert.Equal(26m, point.Total));
    }

    [Fact]
    public async Task FutureRange_StopsEveryTypeAtTheEndOfToday()
    {
        var today = DateTime.UtcNow.Date;
        _cash.Add(_pln, today.AddDays(-5), 100m).Add(_pln, today.AddDays(1), 999m);
        _bonds.Add(1, today.AddDays(1), 5m);
        SetBonds(CreateBond(1, 50m, DefaultCurrency.PLN));

        var result = await ReadAsync(start: today.AddDays(-1), end: today.AddDays(10));
        var future = await ReadAsync(start: today.AddDays(2), end: today.AddDays(10));

        Assert.Equal([today.AddDays(-1), today], result.Points.Select(point => point.Date));
        Assert.Equal([100m, 100m], result.Points.Select(point => point.Total));
        _trades.Verify(r => r.GetValuationInputsByUser(_owner, It.IsAny<DateOnly>(), DateOnly.FromDateTime(today), It.IsAny<CancellationToken>()));
        Assert.Null(future.Opening);
        Assert.Empty(future.Points);
    }

    [Fact]
    public async Task BondWithoutAPrice_IsUnknownRatherThanZero_AndNamed()
    {
        var unpriced = CreateBond(1, 50m, DefaultCurrency.PLN);
        unpriced.CalculationMethods = [];
        SetBonds(unpriced, CreateBond(2, 10m, DefaultCurrency.PLN));
        _bonds.Add(1, _start, 1m).Add(2, _start.AddDays(2), 3m);

        var result = await ReadAsync([TransactionKind.Bond]);

        Assert.Equal([0m, null, null, 30m], result.Points.Prepend(result.Opening!).Select(point => point.Bonds));
        Assert.Equal([0m, null, null, 30m], result.Points.Prepend(result.Opening!).Select(point => point.Total));
        Assert.Equal([0m, null, null, 30m], result.Points.Prepend(result.Opening!).Select(point => point.Capital));
        Assert.Equal([false, true, true, true], result.Points.Prepend(result.Opening!).Select(point => point.IsPartial));
        Assert.Equal([new TransactionMissingHoldingDto(TransactionKindDto.Bond, "Bond 1")], result.MissingHoldings);
    }

    [Fact]
    public async Task InvestmentWithoutAPriceOrCost_IsLeftOutAndNamed()
    {
        _cash.Add(_usd, _start.AddDays(-9), 10m);
        Holdings(("SPY", "USD", [1m, 1m, 2m, 3m]), ("ZZZ", "USD", [null, -1m, -1m, null]));

        var result = await ReadAsync();

        Assert.Equal([11m, 11m, 12m, 13m], result.Points.Prepend(result.Opening!).Select(point => point.Total));
        Assert.Equal([false, true, true, false], result.Points.Prepend(result.Opening!).Select(point => point.IsPartial));
        Assert.Equal([new TransactionMissingHoldingDto(TransactionKindDto.Investment, "ZZZ")], result.MissingHoldings);
    }

    [Fact]
    public async Task OnlyInvestments_AddCapitalAndBenchmarkInTheSameCurrency()
    {
        Holdings(("SPY", "USD", [null, 10m, 10m, 10m]), ("DAX", "EUR", [null, null, 10m, 10m]));
        Rates("USD", "PLN", (_start, 4m), (_start.AddDays(2), 5m));
        Rates("EUR", "PLN", (_start, 2m));
        _capital.Setup(s => s.GetCapitalSeriesAsync(_owner, It.Is<Currency>(c => c.ShortName == "PLN"), _start.AddDays(-1), _end,
                It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new long[] { 0, 1 })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Daily(_start, 44.004m));
        _benchmark.Setup(s => s.GetBenchmarkSeriesAsync(null, _owner, It.Is<Currency>(c => c.ShortName == "PLN"), _start.AddDays(-1), _end,
                It.Is<IReadOnlySet<long>>(ids => ids.SetEquals(new long[] { 0, 1 })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvestmentBenchmarkSeries(Daily(_start.AddDays(1), 50m)));

        // Dividends have no value of their own: they stand for the investments that pay them.
        var result = await ReadAsync([TransactionKind.Dividend]);

        Assert.Equal([0m, 40m, 60m, 70m], result.Points.Prepend(result.Opening!).Select(point => point.Investments));
        Assert.Equal([0m, 44m, 44m, 44m], result.Points.Prepend(result.Opening!).Select(point => point.Capital));
        // A day whose benchmark is unknown has none, rather than zero.
        Assert.Equal([0m, null, 50m, 50m], result.Points.Prepend(result.Opening!).Select(point => point.Benchmark));
        Assert.Equal(TransactionHoldingsValueService.DefaultBenchmarkName, result.BenchmarkName);
        Assert.Equal([TransactionKindDto.Investment], result.Kinds);
    }

    [Fact]
    public async Task PurchaseCost_ComesInTheTargetCurrencyAndStillNamesItsOwn()
    {
        _cash.Add(_pln, _start.AddDays(-9), 100m);
        Holdings(("SPY", "USD", []));
        _valuation.Setup(s => s.GetDailyValuesAsync(_owner, It.Is<Currency>(c => c.ShortName == "PLN"), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new InvestmentDayValue(_start, 0, 80m, "PLN", IsCost: true)]);

        var result = await ReadAsync();

        Assert.Equal(180m, result.Points[0].Total);
        Assert.Equal(["USD"], result.ConvertedCurrencies);
        Assert.Empty(_rateLoads);
    }

    [Fact]
    public async Task SeveralTypes_HaveNoCapitalOrBenchmark()
    {
        _cash.Add(_usd, _start.AddDays(-9), 10m);
        Holdings(("SPY", "USD", [1m, 1m, 1m, 1m]));

        var result = await ReadAsync();

        Assert.All(result.Points, point => Assert.Equal((null, null), (point.Capital, point.Benchmark)));
        Assert.Null(result.BenchmarkName);
    }

    [Fact]
    public async Task SearchLabelAndDirection_DoNotChangeTheValues()
    {
        _cash.Add(_pln, _start.AddDays(-9), 100m).Add(_pln, _start.AddDays(1), -30m);
        var query = new TransactionLogQuery(_start, _end);

        var all = await CreateService().GetAsync(_owner, query, CancellationToken.None);
        var filtered = await CreateService().GetAsync(_owner, query with { Search = "rent", Direction = TransactionFlow.In, Labels = ["Home"] }, CancellationToken.None);

        Assert.Equal(all.Points, filtered.Points);
    }

    private Task<TransactionDailyValuesDto> ReadAsync(TransactionKind[]? kinds = null, string[]? currencies = null, DateTime? start = null, DateTime? end = null) =>
        CreateService().GetAsync(_owner, new TransactionLogQuery(start ?? _start, end ?? _end, Kinds: kinds, Currencies: currencies), CancellationToken.None);

    private TransactionDailyValuesService CreateService()
    {
        var context = new BondDashboardContext(_bondDetails.Object);
        var currencies = CurrencyBalanceServiceTests.CreateCurrencyRepository(DefaultCurrency.PLN, DefaultCurrency.USD, _euro);
        return new(_cash, _bonds, context, _trades.Object, _listings.Object, _valuation.Object, _capital.Object, _benchmark.Object,
            new TransactionHoldingsValueService(_appreciation.Object, [], _bonds, context, _trades.Object, _valuation.Object, _capital.Object,
                _benchmark.Object, currencies, _users.Object, _listings.Object),
            currencies, _users.Object, new MoneyFlowRateCache(_exchange.Object), NullLogger<TransactionDailyValuesService>.Instance);
    }

    private void PreferredCurrency(int id) =>
        _users.Setup(r => r.GetUser(_owner)).ReturnsAsync(new User { UserId = _owner, Login = "owner", CreationDate = _start, PreferredCurrencyId = id });

    private void Rates(string from, string to, params (DateTime Date, decimal? Value)[] rates)
    {
        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == from), It.Is<Currency>(c => c.ShortName == to), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end) => Load(start, end));

        List<(DateTime, decimal?)> Load(DateTime start, DateTime end)
        {
            _rateLoads.Add((from, to, start, end));
            return [.. rates.Where(rate => rate.Date >= start && rate.Date <= end)];
        }
    }

    // One value per day from the opening day on: null is not held, negative is held without a value.
    private void Holdings(params (string Ticker, string Currency, decimal?[] Values)[] holdings)
    {
        _trades.Setup(r => r.GetValuationInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs([.. holdings.Select((_, id) => new IInvestmentTransactionRepository.UserValuationOpeningPosition(id, 1m))], []));
        _listings.Setup(r => r.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. holdings.Select((holding, id) => new AssetListing { Id = id, Ticker = holding.Ticker, TradingCurrency = holding.Currency })]);
        _valuation.Setup(s => s.GetDailyValuesAsync(_owner, It.IsAny<Currency>(), _start.AddDays(-1), _end, It.IsAny<IReadOnlySet<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. holdings.SelectMany((holding, id) => holding.Values.Select((value, day) => (value, day)).Where(x => x.value is not null)
                .Select(x => new InvestmentDayValue(_start.AddDays(x.day - 1), id, x.value < 0m ? null : x.value, holding.Currency, IsCost: false)))]);
    }

    private static Dictionary<DateTime, decimal> Daily(DateTime from, decimal value) =>
        Enumerable.Range(0, (_end.Date - from).Days + 1).ToDictionary(day => from.AddDays(day), _ => value);

    private void SetBonds(params BondDetails[] details) =>
        _bondDetails.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(details);

    private static BondDetails CreateBond(int id, decimal unitValue, Currency currency) =>
        new($"Bond {id}", "Issuer", new DateOnly(2023, 1, 1), new DateOnly(2040, 1, 1),
            [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = "2040-01-01", Rate = 0m }],
            currency, BondType.InflationBond, unitValue)
        { Id = id };
}