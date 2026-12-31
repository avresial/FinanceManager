using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.InvestmentPaycheck;
using FinanceManager.Application.MoneyFlow.NetWorth;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Trait("Category", "Unit")]
public class InvestmentValuationServiceTests
{
    private static readonly Currency _usd = new(1, "USD", "$");
    private const int _accountId = 7;
    private const int _userId = 7;

    private readonly Mock<IInvestmentTransactionRepository> _transactionRepository = new();
    private readonly Mock<IInvestmentPriceProvider> _priceProvider = new() { CallBase = true };
    private readonly Mock<ICurrencyExchangeService> _currencyExchangeService = new();

    private InvestmentValuationService CreateSut()
    {
        var quotes = new Mock<IPriceQuoteRepository>();
        quotes.Setup(q => q.GetFirstQuoteTimes(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, DateTimeOffset>());
        return new(_transactionRepository.Object, _priceProvider.Object, CreateCapitalSut(), quotes.Object,
            new MoneyFlowRateCache(_currencyExchangeService.Object), NullLogger<InvestmentValuationService>.Instance);
    }

    private InvestmentCapitalSeriesService CreateCapitalSut() =>
        new(_transactionRepository.Object, _currencyExchangeService.Object);

    private static InvestmentTransaction Tx(
        long listingId,
        InvestmentTransactionType type,
        decimal qty,
        DateOnly tradeDate,
        int? accountId = _accountId,
        decimal unitPrice = 1m,
        decimal? fee = null,
        long id = 0,
        int userId = _userId) =>
        new()
        {
            EntryId = id,
            UserId = userId,
            AssetListingId = listingId,
            Type = type,
            Quantity = qty,
            UnitPrice = unitPrice,
            Currency = "USD",
            TradeDate = tradeDate,
            Fee = fee
        };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnquotedBuy_UsesAsOfRateForRemainingCost_OrLeavesItUnavailable(bool rateAvailable)
    {
        var day = new DateOnly(2024, 6, 12);
        var asOf = day.ToDateTime(TimeOnly.MinValue);
        SetupPrices(10, []);
        var foreign = Tx(10, InvestmentTransactionType.Buy, 2m, day.AddDays(-2), unitPrice: 20m, fee: 2m);
        foreign.Currency = "EUR";
        SetupTransactions([Tx(10, InvestmentTransactionType.Buy, 2m, day.AddDays(-3), unitPrice: 10m), foreign,
            Tx(10, InvestmentTransactionType.Sell, 2m, day.AddDays(-1))]);
        _transactionRepository.Setup(x => x.GetHoldingsByUserAsOf(_userId, day, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Holding(10, 2m)]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd, It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync([]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd, asOf))
            .ReturnsAsync(rateAvailable ? 3m : null);

        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd, asOf, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rateAvailable ? 3m : null);

        var valuation = CreateSut();
        var assets = new AssetsServiceInvestment(valuation, _transactionRepository.Object, CreateCapitalSut(), Mock.Of<IDividendPaymentRepository>());
        var row = Assert.Single(await valuation.GetHoldingValuesAsync(_userId, [Holding(10, 2m)], _usd, asOf, TestContext.Current.CancellationToken));
        Assert.False(row.IsPriced);
        Assert.Equal(rateAvailable, row.HasValue);
        var series = await assets.GetAssetsTimeSeries(_userId, _usd, asOf.AddDays(-1), asOf);
        Assert.All(series, point => Assert.False(point.IsPriced));
        Assert.Equal(rateAvailable ? 73m : 0m, series[^1].Value);
        var estimate = (await assets.GetForUserAsync(_userId, _usd, asOf, TestContext.Current.CancellationToken))!;
        Assert.Equal(rateAvailable ? 73m : 0m, estimate.CostBasis);
        // Without any rate the holding is excluded from the totals rather than valued at cost, so it is not counted as "Not priced".
        Assert.Equal(rateAvailable ? 1 : 0, estimate.UnpricedInstrumentsCount);
        Assert.Equal(rateAvailable ? 0 : 1, estimate.ExcludedInstrumentsCount);

        _priceProvider.Setup(x => x.GetPricePerUnitAsync(10, _usd, asOf, It.IsAny<CancellationToken>())).ReturnsAsync(50m);
        var priced = (await assets.GetForUserAsync(_userId, _usd, asOf, TestContext.Current.CancellationToken))!;
        Assert.Equal(estimate.CostBasis, priced.CostBasis);
        Assert.Equal(0, priced.UnpricedInstrumentsCount);
        Assert.Equal(rateAvailable ? 0 : 1, priced.ExcludedInstrumentsCount);
    }

    [Fact]
    public async Task FirstQuoteAfterSaleAndRepurchase_ChangesOnlyMarketValue()
    {
        var day = new DateOnly(2024, 6, 12);
        var asOf = day.ToDateTime(TimeOnly.MinValue);
        SetupTransactions([Tx(10, InvestmentTransactionType.Buy, 1, day.AddDays(-3), unitPrice: 100m),
            Tx(10, InvestmentTransactionType.Sell, 1, day.AddDays(-2)),
            Tx(10, InvestmentTransactionType.Buy, 1, day.AddDays(-1), unitPrice: 200m)]);
        _transactionRepository.Setup(x => x.GetHoldingsByUserAsOf(_userId, day, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Holding(10, 1m)]);
        var assets = new AssetsServiceInvestment(CreateSut(), _transactionRepository.Object, CreateCapitalSut(), Mock.Of<IDividendPaymentRepository>());
        var estimate = (await assets.GetForUserAsync(_userId, _usd, asOf, TestContext.Current.CancellationToken))!;
        _priceProvider.Setup(x => x.GetPricePerUnitAsync(10, _usd, asOf, It.IsAny<CancellationToken>())).ReturnsAsync(225m);
        var market = (await assets.GetForUserAsync(_userId, _usd, asOf, TestContext.Current.CancellationToken))!;

        Assert.Equal((200m, 200m, 1), (estimate.CostBasis, estimate.CurrentValue, estimate.UnpricedInstrumentsCount));
        Assert.Equal((200m, 225m, 0), (market.CostBasis, market.CurrentValue, market.UnpricedInstrumentsCount));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssetsChart_OmitsIncompleteCloseEvenWithAnotherPricedHolding(bool mixed)
    {
        var start = new DateTime(2024, 6, 12);
        var end = start.AddDays(1);
        var purchase = DateOnly.FromDateTime(start);
        SetupTransactions(Tx(10, InvestmentTransactionType.Buy, 2m, purchase),
            Tx(20, InvestmentTransactionType.Buy, mixed ? 1m : 0m, purchase));
        SetupPrices(10, new() { [start] = 50m });
        SetupPrices(20, new() { [start] = 30m, [end] = 30m });
        var quotes = new Mock<IPriceQuoteRepository>();
        quotes.Setup(q => q.GetFirstQuoteTimes(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, DateTimeOffset> { [10] = new(start, TimeSpan.Zero) });
        var valuation = new InvestmentValuationService(_transactionRepository.Object, _priceProvider.Object, CreateCapitalSut(),
            quotes.Object, new MoneyFlowRateCache(_currencyExchangeService.Object), NullLogger<InvestmentValuationService>.Instance);
        var chart = await valuation.GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(mixed ? 130m : 100m, Assert.Single(chart).Value);
        Assert.True(chart.ContainsKey(start));

        // The Assets total keeps what could be valued and says the day is incomplete.
        var assets = await new AssetsServiceInvestment(valuation, _transactionRepository.Object, CreateCapitalSut(), Mock.Of<IDividendPaymentRepository>())
            .GetAssetsTimeSeries(_userId, _usd, start, end);
        Assert.Equal([(start, mixed ? 130m : 100m, true), (end, mixed ? 30m : 0m, false)], assets.Select(p => (p.DateTime, p.Value, p.IsPriced)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleDayNetWorth_UsesPriorRateForForeignCashBondsAndInvestments(bool published)
    {
        var day = new DateTime(2024, 6, 12);
        var previous = day.AddDays(-1);
        SetupTransactions(Tx(10, InvestmentTransactionType.Buy, 2m, DateOnly.FromDateTime(previous)));
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(10, It.IsAny<DateTime>(), day, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote> { [day] = new() { Currency = "USD", Price = 50m } });
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), DefaultCurrency.PLN, It.IsAny<DateTime>(), day))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime _) =>
                published && from == day.AddDays(-7) ? [(previous, 4m)] : []);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), DefaultCurrency.PLN, It.IsAny<DateTime>(), day, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime _, CancellationToken _) =>
                published && from == day.AddDays(-7) ? [(previous, 4m)] : []);
        var details = new Mock<IBondDetailsRepository>();
        details.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new BondDetails("Bond", "Issuer", new(2023, 1, 1), new(2030, 1, 1),
                [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = "2030-01-01", Rate = 0m }],
                _usd, BondType.InflationBond, 10m) { Id = 1 }]);
        var cash = new InMemoryOwnerLedger().Add(_usd.Id, previous, 5m).Add(DefaultCurrency.PLN.Id, previous, 7m);
        var bonds = new InMemoryOwnerLedger().Add(1, previous, 3m);
        var service = new NetWorthService(cash, bonds, new BondDashboardContext(details.Object), CreateSut(),
            CurrencyBalanceServiceTests.CreateCurrencyRepository(_usd, DefaultCurrency.PLN),
            new MoneyFlowRateCache(_currencyExchangeService.Object), NullLogger<NetWorthService>.Instance);
        HashSet<string> skipped = [];

        var point = await service.GetNetWorthPoint(_userId, DefaultCurrency.PLN, day);
        var series = await service.GetNetWorthSeries(_userId, DefaultCurrency.PLN, day, day, skipped, TestContext.Current.CancellationToken);

        Assert.Equal(published ? 547m : 7m, point.Value);
        Assert.Equal(point.Value, Assert.Single(series).Value);
        Assert.Equal(published ? [] : new[] { "USD" }, skipped);
    }

    [Fact]
    public async Task PaycheckEstimate_ValuesForeignHoldingAtFridaysRate_WhenSaturdayHasNone()
    {
        var saturday = new DateTime(2024, 6, 15, 0, 0, 0, DateTimeKind.Utc);
        SetupTransactions(Tx(10, InvestmentTransactionType.Buy, 2m, new DateOnly(2024, 1, 10)));
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(10, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote> { [saturday] = new() { Currency = "USD", Price = 50m } });
        // Answers like the exchange service: only the published days inside the requested range.
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), DefaultCurrency.PLN, It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime _) => from < saturday ? [(saturday.AddDays(-1), 4m)] : []);
        var labels = new Mock<IFinancialLabelsRepository>();
        labels.Setup(x => x.GetLabels(It.IsAny<CancellationToken>())).Returns(AsyncEnumerable.Empty<FinancialLabel>());
        var ledger = new InMemoryOwnerLedger();
        var paycheck = new InvestmentPaycheckEstimatorService(ledger, labels.Object, CreateSut(), ledger,
            new BondDashboardContext(Mock.Of<IBondDetailsRepository>()), Mock.Of<ICurrencyRepository>(),
            new MoneyFlowRateCache(_currencyExchangeService.Object), NullLogger<InvestmentPaycheckEstimatorService>.Instance);

        var estimate = await paycheck.GetEstimate(_userId, DefaultCurrency.PLN, saturday, 0.06m);

        Assert.Equal(400m, estimate.InvestableAssetsValue);
        Assert.Equal(2m, estimate.SustainableMonthlyPaycheck);
        Assert.Empty(estimate.MissingCurrencies);
    }

    [Fact]
    public async Task BalanceSeries_ConvertsOnlyOpenPositions_AndSkipsMissingRatesInsteadOfUsingUsdAmounts()
    {
        var day = new DateOnly(2024, 6, 12);
        var start = day.ToDateTime(TimeOnly.MinValue);
        var end = start.AddDays(1);
        SetupTransactions(Tx(10, InvestmentTransactionType.Buy, 2m, day.AddDays(-1)),
            Tx(20, InvestmentTransactionType.Buy, 3m, day.AddDays(-1)),
            Tx(20, InvestmentTransactionType.Sell, 3m, day.AddDays(1)));
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(10, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote>
            {
                [start] = new() { Currency = "USD", Price = 50m },
                [end] = new() { Currency = "GBP", Price = 30m }
            });
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(20, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote>
            {
                [start] = new() { Currency = "EUR", Price = 12m },
                [end] = new() { Currency = "CHF", Price = 13m }
            });
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), DefaultCurrency.PLN, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "GBP"), DefaultCurrency.PLN, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 5m)]);
        HashSet<string> skipped = [];

        var series = await CreateSut().GetUserBalanceSeriesAsync(_userId, DefaultCurrency.PLN, start, end,
            skipped, TestContext.Current.CancellationToken);

        Assert.Equal(0m, series.GetValueOrDefault(start)?.Value ?? 0m);
        Assert.Equal(300m, series[end].Value);
        Assert.Equal(["EUR", "USD"], skipped.Order());
        _currencyExchangeService.Verify(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "CHF"),
            It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _priceProvider.Verify(x => x.GetPricePerUnitSeriesAsync(It.IsAny<long>(), It.IsAny<Currency>(),
            It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task UnquotedHolding_CountsRemainingCostInNetWorthAndDistribution()
    {
        var date = new DateTime(2024, 6, 30);
        var day = DateOnly.FromDateTime(date);
        InvestmentTransaction[] trades = [
            Tx(10, InvestmentTransactionType.Buy, 4m, day.AddDays(-2), unitPrice: 49m, fee: 4m),
            Tx(10, InvestmentTransactionType.Sell, 2m, day.AddDays(-1), unitPrice: 80m)
        ];
        SetupTransactions(trades);
        _transactionRepository.Setup(x => x.GetByUser(_userId, DateOnly.MinValue, day.AddDays(1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(trades);
        _transactionRepository.Setup(x => x.GetHoldingsByUserAsOf(_userId, day, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Holding(10, 2m)]);
        var valuation = CreateSut();
        var netWorth = new NetWorthService(new InMemoryOwnerLedger(), new InMemoryOwnerLedger(),
            new BondDashboardContext(Mock.Of<IBondDetailsRepository>()), valuation,
            CurrencyBalanceServiceTests.CreateCurrencyRepository(_usd), new MoneyFlowRateCache(Mock.Of<ICurrencyExchangeService>()),
            NullLogger<NetWorthService>.Instance);
        var assets = new AssetsServiceInvestment(valuation, _transactionRepository.Object,
            CreateCapitalSut(), Mock.Of<IDividendPaymentRepository>());

        var quotedDay = date.AddDays(1);
        SetupPrices(10, new() { [quotedDay] = 75m });
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(10, date, quotedDay, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote> { [quotedDay] = new() { Currency = "USD", Price = 75m } });
        _priceProvider.Setup(x => x.GetNativePriceSeriesAsync(10, date, date, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote>());
        var history = await new AssetsService([assets]).GetAssetsTimeSeries(_userId, _usd, date, quotedDay);
        var netHistory = await netWorth.GetNetWorthSeries(_userId, _usd, date, quotedDay, cancellationToken: TestContext.Current.CancellationToken);
        foreach (var series in new[] { history, netHistory })
        {
            var fallback = Assert.Single(series, x => x.DateTime == date);
            Assert.Equal(100m, fallback.Value);
            Assert.False(fallback.IsPriced);
            var market = Assert.Single(series, x => x.DateTime == quotedDay);
            Assert.Equal(150m, market.Value);
            Assert.True(market.IsPriced);
        }
        var distribution = await assets.GetEndAssetsDistribution(_userId, _usd, date, TestContext.Current.CancellationToken);
        Assert.False(Assert.Single(distribution.PerPosition).IsPriced);
        Assert.False(Assert.Single(distribution.PerType).IsPriced);
        var investmentsCard = await assets.GetForUserAsync(_userId, _usd, date, TestContext.Current.CancellationToken);
        Assert.NotNull(investmentsCard);
        Assert.Equal(100m, investmentsCard.CostBasis);
        Assert.Equal(100m, investmentsCard.CurrentValue);
        Assert.Equal(1, investmentsCard.UnpricedInstrumentsCount);
        var netWorthValue = await netWorth.GetNetWorth(_userId, _usd, date);
        Assert.Multiple(
            () => Assert.Equal(100m, distribution.PerType.Sum(x => x.Value)),
            () => Assert.Equal(100m, distribution.PerPosition.Sum(x => x.Value)),
            () => Assert.Equal(100m, netWorthValue));
    }

    [Fact]
    public async Task GetUserValueByListing_PricesPooledHoldingsPerListing_AndKeepsUnpricedOnes()
    {
        var asOf = new DateTime(2024, 6, 30, 12, 0, 0);
        _transactionRepository
            .Setup(x => x.GetHoldingsByUserAsOf(7, DateOnly.FromDateTime(asOf), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Holding(10, 5m), Holding(20, -2m), Holding(30, 4m)]);
        _priceProvider.Setup(x => x.GetPricePerUnitAsync(10, _usd, asOf, It.IsAny<CancellationToken>())).ReturnsAsync(3m);
        _priceProvider.Setup(x => x.GetPricePerUnitAsync(20, _usd, asOf, It.IsAny<CancellationToken>())).ReturnsAsync(10m);
        _priceProvider.Setup(x => x.GetPricePerUnitAsync(30, _usd, asOf, It.IsAny<CancellationToken>())).ReturnsAsync(0m);

        SetupCapitalFlowInputs([Tx(30, InvestmentTransactionType.Buy, 4m, DateOnly.FromDateTime(asOf), unitPrice: 2m)]);
        var values = await CreateSut().GetUserValueByListingAsync(7, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(new Dictionary<long, decimal> { [10] = 15m, [20] = -20m, [30] = 8m }, values);
    }

    [Fact]
    public async Task GetUserValueSeries_PoolsTradesAcrossAccountsAndUnlinkedTrades_WithAnExplicitClosingZero()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 4);
        _transactionRepository
            .Setup(x => x.GetValuationInputsByUser(7, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs(
                [new(10, 2m)],
                [new(10, new DateOnly(2024, 1, 2), 3m), new(10, new DateOnly(2024, 1, 4), -5m)]));
        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(10, _usd, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal>
            {
                [new DateTime(2024, 1, 1)] = 10m,
                [new DateTime(2024, 1, 2)] = 10m,
                [new DateTime(2024, 1, 3)] = 10m,
                [new DateTime(2024, 1, 4)] = 10m
            });

        var series = await CreateSut().GetUserValueSeriesAsync(7, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal([20m, 50m, 50m, 0m], series.OrderBy(x => x.Key).Select(x => x.Value));
    }

    [Fact]
    public async Task GetUserValueSeries_SkipsPositionsClosedBeforeTheWindow_AndReturnsEmptyWithoutTrades()
    {
        var start = new DateTime(2024, 2, 1);
        var end = new DateTime(2024, 2, 3);
        _transactionRepository
            .Setup(x => x.GetValuationInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs([], []));

        Assert.Empty(await CreateSut().GetUserValueSeriesAsync(-5, _usd, start, end, TestContext.Current.CancellationToken));
        _priceProvider.Verify(x => x.GetPricePerUnitSeriesAsync(It.IsAny<long>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Empty(await CreateSut().GetUserValueSeriesAsync(7, _usd, end, start, TestContext.Current.CancellationToken));
    }

    private static FinanceManager.Domain.Transactions.Investments.Dtos.InvestmentHolding Holding(long listingId, decimal units) =>
        new(listingId, $"T{listingId}", "XLON", FinanceManager.Domain.Assets.Entities.AssetType.ETF, units);

    [Fact]
    public async Task GetUserValueSeries_CarriesHoldingsForward_AndPricesPerDay()
    {
        var start = new DateTime(2024, 1, 1); // Monday
        var end = new DateTime(2024, 1, 4);

        // Buy 2 on Jan 1, buy 1 more on Jan 3 → holding is 2 on Jan 1-2, then 3 on Jan 3-4.
        SetupTransactions(
            Tx(10, InvestmentTransactionType.Buy, 2m, new DateOnly(2024, 1, 1)),
            Tx(10, InvestmentTransactionType.Buy, 1m, new DateOnly(2024, 1, 3)));

        // Flat price of 10 every day in the window.
        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(10, _usd, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal>
            {
                [new DateTime(2024, 1, 1)] = 10m,
                [new DateTime(2024, 1, 2)] = 10m,
                [new DateTime(2024, 1, 3)] = 10m,
                [new DateTime(2024, 1, 4)] = 10m
            });

        var series = await CreateSut().GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(20m, series[new DateTime(2024, 1, 1)]); // 2 * 10
        Assert.Equal(20m, series[new DateTime(2024, 1, 2)]); // holding carried forward
        Assert.Equal(30m, series[new DateTime(2024, 1, 3)]); // 3 * 10
        Assert.Equal(30m, series[new DateTime(2024, 1, 4)]);
    }

    [Fact]
    public async Task GetUserValueSeries_SeedsHoldingsFromBeforeWindow()
    {
        var start = new DateTime(2024, 2, 1);
        var end = new DateTime(2024, 2, 2);

        // The only purchase happened before the window; the holding must be carried into it.
        SetupTransactions(
            Tx(10, InvestmentTransactionType.Buy, 5m, new DateOnly(2024, 1, 15)));
        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(10, _usd, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal>
            {
                [new DateTime(2024, 2, 1)] = 8m,
                [new DateTime(2024, 2, 2)] = 9m
            });

        var series = await CreateSut().GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(40m, series[new DateTime(2024, 2, 1)]); // 5 * 8
        Assert.Equal(45m, series[new DateTime(2024, 2, 2)]); // 5 * 9
    }

    [Fact]
    public async Task GetUserValueSeries_SkipsPriceHistory_ForPositionClosedBeforeValuationWindow()
    {
        var start = new DateTime(2024, 2, 1);
        var end = new DateTime(2024, 2, 2);

        // Position was bought and fully sold before the valuation window opened.
        SetupTransactions(
            Tx(10, InvestmentTransactionType.Buy, 5m, new DateOnly(2024, 1, 10)),
            Tx(10, InvestmentTransactionType.Sell, 5m, new DateOnly(2024, 1, 20)));

        var series = await CreateSut().GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Empty(series);
        _priceProvider.Verify(
            x => x.GetPricePerUnitSeriesAsync(10, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetUserValueSeries_OnlyFetchesPriceHistoryForActiveListings_WhenAccountHasClosedPosition()
    {
        var start = new DateTime(2024, 2, 1);
        var end = new DateTime(2024, 2, 2);

        // Listing 10 was fully closed before the window; Listing 20 is still held.
        SetupTransactions(
            Tx(10, InvestmentTransactionType.Buy, 5m, new DateOnly(2024, 1, 10)),
            Tx(10, InvestmentTransactionType.Sell, 5m, new DateOnly(2024, 1, 20)),
            Tx(20, InvestmentTransactionType.Buy, 2m, new DateOnly(2024, 1, 15)));

        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(20, _usd, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal>
            {
                [start] = 50m,
                [end] = 55m
            });

        var series = await CreateSut().GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(100m, series[start]); // 2 * 50
        Assert.Equal(110m, series[end]);   // 2 * 55

        _priceProvider.Verify(
            x => x.GetPricePerUnitSeriesAsync(10, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _priceProvider.Verify(
            x => x.GetPricePerUnitSeriesAsync(20, _usd, start, end, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetUserValueSeries_PreservesInWindowOpenAndClose()
    {
        var start = new DateTime(2024, 2, 1);
        var end = new DateTime(2024, 2, 3);

        // Position opens on Day 2 and closes on Day 3 (both in-window). Opening holding is 0.
        SetupTransactions(
            Tx(10, InvestmentTransactionType.Buy, 3m, new DateOnly(2024, 2, 2)),
            Tx(10, InvestmentTransactionType.Sell, 3m, new DateOnly(2024, 2, 3)));

        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(10, _usd, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, decimal>
            {
                [start] = 10m,
                [start.AddDays(1)] = 15m,
                [end] = 20m
            });

        var series = await CreateSut().GetUserValueSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(start, series.Keys);
        Assert.Equal(45m, series[start.AddDays(1)]); // 3 * 15
        Assert.Equal(0m, series[end]); // explicit closing zero after sell

        _priceProvider.Verify(
            x => x.GetPricePerUnitSeriesAsync(10, _usd, start, end, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetCapitalSeries_TracksRemainingCostBasis_CarriesOpeningCapital_AndCombinesSameDayFlows()
    {
        var start = new DateTime(2024, 1, 2);
        var end = new DateTime(2024, 1, 4);
        SetupTransactions(
            Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 1), unitPrice: 10m, fee: 2m),
            Tx(1, InvestmentTransactionType.Buy, 2m, new DateOnly(2024, 1, 2), unitPrice: 10m, fee: 1m),
            Tx(1, InvestmentTransactionType.Buy, 1m, new DateOnly(2024, 1, 2), unitPrice: 5m),
            Tx(1, InvestmentTransactionType.Sell, 1m, new DateOnly(2024, 1, 3), unitPrice: 15m, fee: 1m));

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(128m, series[start]);
        Assert.Equal(128m * 12m / 13m, series[start.AddDays(1)]);
        Assert.Equal(128m * 12m / 13m, series[end]);
        Assert.Equal(128m * 12m / 13m, series[start.AddDays(2)]);
    }

    [Fact]
    public async Task GetCapitalSeries_ConvertsEachCashFlowUsingOneHistoricalRateRange()
    {
        var start = new DateTime(2024, 1, 2);
        var end = new DateTime(2024, 1, 3);
        var eur = new Currency(2, "EUR", "€");
        var transactions = new[]
        {
            Tx(1, InvestmentTransactionType.Buy, 2m, new DateOnly(2024, 1, 2), unitPrice: 100m),
            Tx(1, InvestmentTransactionType.Sell, 1m, new DateOnly(2024, 1, 3), unitPrice: 50m)
        };
        foreach (var transaction in transactions)
            transaction.Currency = eur.ShortName;
        SetupTransactions(transactions);

        _currencyExchangeService
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "EUR"),
                It.Is<Currency>(currency => currency.ShortName == "PLN"),
                start,
                end,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                (start, (decimal?)2m),
                (end, (decimal?)3m)
            ]);

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, DefaultCurrency.PLN, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(400m, series[start]);
        Assert.Equal(200m, series[end]);
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "EUR"),
                It.Is<Currency>(currency => currency.ShortName == "PLN"),
                start,
                end,
                TestContext.Current.CancellationToken),
            Times.Once);
    }

    [Fact]
    public async Task GetCapitalSeries_KeepsEveryDay_WhenOnePositionCannotBeConverted()
    {
        var start = new DateTime(2024, 1, 1);
        var end = start.AddDays(2);
        var yen = Tx(2, InvestmentTransactionType.Buy, 1m, new DateOnly(2024, 1, 2), unitPrice: 1000m);
        yen.Currency = "JPY";
        SetupTransactions([Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 1), unitPrice: 10m), yen]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((decimal?)null);
        var capital = CreateCapitalSut();

        var series = await capital.GetCapitalSeriesAsync(_userId, _usd, start, end, TestContext.Current.CancellationToken);
        var listings = await capital.GetListingCapitalSeriesAsync(_userId, _usd, start, end, new HashSet<long> { 1, 2 }, TestContext.Current.CancellationToken);

        Assert.Equal([100m, 100m, 100m], series.OrderBy(p => p.Key).Select(p => p.Value));
        Assert.Equal(3, listings[1].Count);
        // The listing's own series has no cost from the unconvertible buy onward, so that holding stays not priced.
        Assert.Equal([start], listings[2].Keys);
    }

    [Theory]
    [InlineData("GBX", "GBP")]
    [InlineData("GBP.", "GBP")]
    [InlineData("ZAC", "ZAR")]
    [InlineData("ILA", "ILS")]
    public async Task GetCapitalSeries_NormalizesMinorTransactionCurrencyWithoutListingMultiplier(string minorCurrency, string majorCurrency)
    {
        var date = new DateTime(2024, 1, 1);
        _transactionRepository.Setup(x => x.GetCapitalFlowInputsByUser(
                _userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new IInvestmentTransactionRepository.UserCapitalFlowInput(
                1, 1, DateOnly.FromDateTime(date), InvestmentTransactionType.Buy,
                2m, 100m, null, minorCurrency)]);

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, new Currency(0, majorCurrency, majorCurrency), date, date, TestContext.Current.CancellationToken);

        Assert.Equal(2m, series[date]);
    }

    [Fact]
    public async Task GetCapitalSeries_SellRemovesHistoricalCostBasis_NotSaleProceedsOrFees()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 2);
        SetupTransactions(
            Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 1), unitPrice: 100m, id: 1),
            Tx(1, InvestmentTransactionType.Sell, 2m, new DateOnly(2024, 1, 2), unitPrice: 1_000m, fee: 50m, id: 2));

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(1_000m, series[start]);
        Assert.Equal(800m, series[end]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetCapitalSeries_IgnoresNonPositiveBuyQuantities(decimal quantity)
    {
        var date = new DateTime(2024, 1, 1);
        SetupTransactions(Tx(1, InvestmentTransactionType.Buy, quantity, DateOnly.FromDateTime(date), unitPrice: 100m, fee: 10m));

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, date, date, TestContext.Current.CancellationToken);

        Assert.Equal(0m, series[date]);
    }

    [Fact]
    public async Task GetCapitalSeries_ReplaysEditedAndDeletedHistory()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 2);
        var firstBuy = Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 1), unitPrice: 100m, id: 1);
        var secondBuy = Tx(1, InvestmentTransactionType.Buy, 5m, new DateOnly(2024, 1, 2), unitPrice: 100m, id: 2);
        var transactions = new List<InvestmentTransaction> { firstBuy, secondBuy };
        SetupCapitalFlowInputs(transactions);

        var initial = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, start, end, TestContext.Current.CancellationToken);

        firstBuy.UnitPrice = 200m;
        transactions.Remove(secondBuy);
        var rebuilt = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(1_000m, initial[start]);
        Assert.Equal(1_500m, initial[end]);
        Assert.Equal(2_000m, rebuilt[start]);
        Assert.Equal(2_000m, rebuilt[end]);
    }

    [Fact]
    public async Task GetCapitalSeries_ReplaysSameDayHistoryByTransactionId()
    {
        var date = new DateOnly(2024, 1, 2);
        SetupTransactions(
            Tx(1, InvestmentTransactionType.Sell, 2m, date, unitPrice: 1_000m, id: 10),
            Tx(1, InvestmentTransactionType.Buy, 10m, date, unitPrice: 100m, id: 20));

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, date.ToDateTime(TimeOnly.MinValue), date.ToDateTime(TimeOnly.MinValue), TestContext.Current.CancellationToken);

        Assert.Equal(1_000m, series[date.ToDateTime(TimeOnly.MinValue)]);
    }

    [Fact]
    public async Task GetCapitalSeries_PoolsOneCostBasisPerListing_AcrossAccountsAndUnlinkedTrades()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 4);
        // 10 @ 100 in account 7, 10 @ 200 in account 8 and 20 @ 300 unlinked pool into 40 units costing 9000;
        // selling 10 from account 7 then removes the pooled average (225 each), not account 7's own cost.
        SetupTransactions(
            Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 1), accountId: 7, unitPrice: 100m, id: 1),
            Tx(1, InvestmentTransactionType.Buy, 10m, new DateOnly(2024, 1, 2), accountId: 8, unitPrice: 200m, id: 2),
            Tx(1, InvestmentTransactionType.Buy, 20m, new DateOnly(2024, 1, 3), accountId: null, unitPrice: 300m, id: 3),
            Tx(1, InvestmentTransactionType.Sell, 10m, new DateOnly(2024, 1, 4), accountId: 7, unitPrice: 999m, id: 4),
            Tx(1, InvestmentTransactionType.Buy, 99m, new DateOnly(2024, 1, 1), accountId: 7, unitPrice: 1m, id: 5, userId: 999));

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Equal(1_000m, series[start]);
        Assert.Equal(3_000m, series[start.AddDays(1)]);
        Assert.Equal(9_000m, series[start.AddDays(2)]);
        Assert.Equal(6_750m, series[end]);
    }

    [Fact]
    public async Task GetCapitalSeries_ForAGuestUserWithANegativeId_ReplaysTheirTrades_AndNothingForUserZero()
    {
        var date = new DateTime(2024, 1, 1);
        SetupTransactions(Tx(1, InvestmentTransactionType.Buy, 3m, new DateOnly(2024, 1, 1), unitPrice: 10m, userId: -3));

        var guest = await CreateCapitalSut().GetCapitalSeriesAsync(-3, _usd, date, date, TestContext.Current.CancellationToken);
        var none = await CreateCapitalSut().GetCapitalSeriesAsync(0, _usd, date, date, TestContext.Current.CancellationToken);

        Assert.Equal(30m, guest[date]);
        Assert.Empty(none);
        _transactionRepository.Verify(x => x.GetCapitalFlowInputsByUser(0, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetCapitalSeries_IgnoresUnknownFutureTransactionTypes()
    {
        var transactions = new[]
        {
            Tx(1, (InvestmentTransactionType)999, 5m, new DateOnly(2024, 1, 1), unitPrice: 100m)
        };
        SetupTransactions(transactions);

        var series = await CreateCapitalSut().GetCapitalSeriesAsync(
            _userId, _usd, new DateTime(2024, 1, 1), new DateTime(2024, 1, 2), TestContext.Current.CancellationToken);

        Assert.Empty(series);
        _currencyExchangeService.VerifyNoOtherCalls();
    }

    private void SetupTransactions(params InvestmentTransaction[] transactions)
    {
        _transactionRepository
            .Setup(x => x.GetValuationInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long userId, DateOnly startDate, DateOnly endDate, CancellationToken _) =>
            {
                var owned = transactions.Where(t => t.UserId == userId).ToList();
                var opening = owned
                    .Where(t => t.TradeDate < startDate)
                    .GroupBy(t => t.AssetListingId)
                    .Select(g => new IInvestmentTransactionRepository.UserValuationOpeningPosition(g.Key, g.Sum(t => t.SignedQuantity)))
                    .Where(p => p.Quantity != 0m)
                    .ToList();

                var trades = owned
                    .Where(t => t.TradeDate >= startDate && t.TradeDate <= endDate)
                    .GroupBy(t => (t.AssetListingId, t.TradeDate))
                    .Select(g => new IInvestmentTransactionRepository.UserValuationTradeInput(g.Key.AssetListingId, g.Key.TradeDate, g.Sum(t => t.SignedQuantity)))
                    .Where(t => t.SignedQuantity != 0m)
                    .ToList();

                return new IInvestmentTransactionRepository.UserValuationInputs(opening, trades);
            });

        SetupCapitalFlowInputs(transactions);
    }

    private void SetupCapitalFlowInputs(IReadOnlyList<InvestmentTransaction> transactions) =>
        _transactionRepository
            .Setup(x => x.GetCapitalFlowInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long userId, DateOnly toDate, CancellationToken _) =>
                transactions
                    .Where(t => t.UserId == userId && t.TradeDate <= toDate)
                    .OrderBy(t => t.TradeDate).ThenBy(t => t.EntryId)
                    .Select(t => new IInvestmentTransactionRepository.UserCapitalFlowInput(
                        t.EntryId,
                        t.AssetListingId,
                        t.TradeDate,
                        t.Type,
                        t.Quantity,
                        t.UnitPrice,
                        t.Fee,
                        t.Currency))
                    .ToList());

    private void SetupPrices(long listingId, Dictionary<DateTime, decimal> prices) =>
        _priceProvider
            .Setup(x => x.GetPricePerUnitSeriesAsync(
                listingId, _usd, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(prices);
}