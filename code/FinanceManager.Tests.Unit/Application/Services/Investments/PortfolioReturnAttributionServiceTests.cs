using FinanceManager.Application.Portfolio.Performance;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Collection("Application")]
[Trait("Category", "Unit")]
public class PortfolioReturnAttributionServiceTests
{
    private const int _userId = 1;
    private const long _listingId = 100;
    private static readonly DateTime _start = new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task GetAsync_SeparatesContributionFeesAndMarketEffect()
    {
        var transaction = Flow(
            1,
            _start,
            InvestmentTransactionType.Buy,
            quantity: 1m,
            unitPrice: 100m,
            fee: 5m,
            currency: "PLN");
        var fixture = CreateFixture(
            [transaction],
            openingHoldings: new Dictionary<long, decimal>(),
            endingHoldings: Holdings(1m));
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(120m);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(120m, result.TotalChange);
        Assert.Equal(100m, result.ExternalCashMovement);
        Assert.Equal(-5m, result.FeeEffect);
        Assert.Equal(25m, result.MarketEffect);
        Assert.Equal(0m, result.FxEffect);
    }

    [Fact]
    public async Task GetAsync_SeparatesWithdrawalFromRangeStartValue()
    {
        var priorBuy = Flow(1, _start.AddDays(-1), InvestmentTransactionType.Buy, 1m, 100m, currency: "PLN");
        var sale = Flow(2, _end, InvestmentTransactionType.Sell, 1m, 90m, currency: "PLN");
        var fixture = CreateFixture(
            [priorBuy, sale],
            openingHoldings: Holdings(1m),
            endingHoldings: new Dictionary<long, decimal>());
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _start, It.IsAny<CancellationToken>()))
            .ReturnsAsync(100m);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(-100m, result.TotalChange);
        Assert.Equal(-90m, result.ExternalCashMovement);
        Assert.Equal(-10m, result.MarketEffect);
        Assert.Equal(0m, result.FeeEffect);
    }

    [Fact]
    public async Task GetAsync_AttributesHistoricalForeignExchangeEffect()
    {
        var transaction = Flow(1, _start, InvestmentTransactionType.Buy, 1m, 100m, currency: "EUR");
        var fixture = CreateFixture(
            [transaction],
            openingHoldings: new Dictionary<long, decimal>(),
            endingHoldings: Holdings(1m));
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(450m);
        fixture.CurrencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "EUR"),
                DefaultCurrency.PLN,
                _start,
                _end,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_start, 4m), (_end, 4.5m)]);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(450m, result.TotalChange);
        Assert.Equal(400m, result.ExternalCashMovement);
        Assert.Equal(50m, result.FxEffect);
        Assert.Equal(0m, result.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_DoesNotAttributeFxBeforeLateContribution()
    {
        var transaction = Flow(1, _end, InvestmentTransactionType.Buy, 1m, 100m, currency: "EUR");
        var fixture = CreateFixture(
            [transaction],
            openingHoldings: new Dictionary<long, decimal>(),
            endingHoldings: Holdings(1m));
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(450m);
        fixture.CurrencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "EUR"),
                DefaultCurrency.PLN,
                _start,
                _end,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_start, 4m), (_end, 4.5m)]);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(450m, result.TotalChange);
        Assert.Equal(450m, result.ExternalCashMovement);
        Assert.Equal(0m, result.FxEffect);
        Assert.Equal(0m, result.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_TracksZeroPricePurchaseForFxAttribution()
    {
        var transaction = Flow(1, _start, InvestmentTransactionType.Buy, 1m, 0m, currency: "EUR");
        var fixture = CreateFixture(
            [transaction],
            openingHoldings: new Dictionary<long, decimal>(),
            endingHoldings: Holdings(1m));
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(450m);
        fixture.CurrencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "EUR"),
                DefaultCurrency.PLN,
                _start,
                _end,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_start, 4m), (_end, 4.5m)]);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(0m, result.ExternalCashMovement);
        Assert.Equal(50m, result.FxEffect);
    }

    [Fact]
    public async Task GetAsync_MissingHistoricalExchangeRateReturnsUnavailable()
    {
        var transaction = Flow(1, _start, InvestmentTransactionType.Buy, 1m, 100m, currency: "EUR");
        var fixture = CreateFixture(
            [transaction],
            openingHoldings: new Dictionary<long, decimal>(),
            endingHoldings: Holdings(1m));

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Unavailable, result.Status);
        Assert.Null(result.TotalChange);
    }

    [Fact]
    public async Task GetAsync_CarriesHoldingsIntoRangeStart()
    {
        var priorBuy = Flow(1, _start.AddDays(-1), InvestmentTransactionType.Buy, 1m, 100m, currency: "PLN");
        var fixture = CreateFixture(
            [priorBuy],
            openingHoldings: Holdings(1m),
            endingHoldings: Holdings(1m));
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _start, It.IsAny<CancellationToken>()))
            .ReturnsAsync(100m);
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(110m);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(10m, result.TotalChange);
        Assert.Equal(0m, result.ExternalCashMovement);
        Assert.Equal(10m, result.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_ReturnsUnavailableWhenBondCalculationDateIsMalformed()
    {
        var bondRange = new OwnerLedgerRange([], [new OwnerLedgerPoint(5, 1, _start, 1m)]);
        var details = new BondDetails(
            "Bond",
            "Issuer",
            DateOnly.FromDateTime(_start),
            DateOnly.FromDateTime(_end.AddYears(1)),
            [new BondCalculationMethod { DateValue = "not-a-date", Rate = 0m }],
            DefaultCurrency.PLN,
            BondType.InflationBond,
            100m)
        {
            Id = 5,
        };
        var fixture = CreateFixture(
            [],
            new Dictionary<long, decimal>(),
            new Dictionary<long, decimal>(),
            bondRange);
        fixture.BondDetailsRepository
            .Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([details]);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Unavailable, result.Status);
        Assert.Null(result.TotalChange);
    }

    [Fact]
    public async Task GetAsync_PoolsBondEntriesFromAllFormerAccountsIntoOnePosition()
    {
        // Two entries of one bond (previously two accounts): the pooled 3 units are valued once, accruing from the latest purchase.
        var bondRange = new OwnerLedgerRange([], [new(5, 1, _start.AddDays(10), 1m), new(5, 2, _start.AddDays(20), 2m)]);
        var fixture = CreateFixture([], new Dictionary<long, decimal>(), new Dictionary<long, decimal>(), bondRange);
        SetupBond(fixture, DefaultCurrency.PLN);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(300m, result.TotalChange);
        Assert.Equal(300m, result.ExternalCashMovement);
        Assert.Equal(0m, result.MarketEffect);
        Assert.Equal(0m, result.FxEffect);
    }

    [Fact]
    public async Task GetAsync_CountsBondEntryPostedDuringTheEndDate()
    {
        var bondRange = new OwnerLedgerRange([], [new(5, 1, _end.AddHours(15), 1m)]);
        var fixture = CreateFixture([], new Dictionary<long, decimal>(), new Dictionary<long, decimal>(), bondRange);
        SetupBond(fixture, DefaultCurrency.PLN);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(100m, result.TotalChange);
        Assert.Equal(100m, result.ExternalCashMovement);
        // The bond range covers the whole UTC day of the end date, not just its midnight.
        fixture.BondReader.Verify(x => x.GetValueRange(
            _userId, _start, _end.Date.AddDays(1).AddTicks(-1), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetAsync_AttributesForeignExchangeEffectOfBondAcrossPooledPositionChanges()
    {
        // 1 USD bond unit at the start, one more 100 days later; the rate moves 4 -> 5 -> 6.
        var middle = _start.AddDays(100);
        var bondRange = new OwnerLedgerRange([], [new(5, 1, _start, 1m), new(5, 2, middle, 1m)]);
        var fixture = CreateFixture([], new Dictionary<long, decimal>(), new Dictionary<long, decimal>(), bondRange);
        SetupBond(fixture, DefaultCurrency.USD);
        fixture.CurrencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == "USD"),
                DefaultCurrency.PLN,
                _start,
                _end,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_start, 4m), (middle, 5m), (_end, 6m)]);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(1200m, result.TotalChange); // 2 units * 100 USD * 6
        Assert.Equal(900m, result.ExternalCashMovement); // 100 * 4 + 100 * 5
        // [start, middle): 1 unit ends at 100 USD * (5 - 4); [middle, end): 2 units end at 200 USD * (6 - 5).
        Assert.Equal(300m, result.FxEffect);
        Assert.Equal(0m, result.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_ReturnsUnavailableWhenAHeldBondHasNoDefinition()
    {
        var bondRange = new OwnerLedgerRange([], [new(7, 1, _start, 1m)]);
        var fixture = CreateFixture([], new Dictionary<long, decimal>(), new Dictionary<long, decimal>(), bondRange);

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task GetAsync_UsesTheOwnersTradesAndHoldingsForNegativeGuestIds()
    {
        const int guestUserId = -4;
        var fixture = CreateFixture(
            [Flow(1, _start, InvestmentTransactionType.Buy, 1m, 100m)],
            new Dictionary<long, decimal>(),
            Holdings(1m),
            userId: guestUserId);
        fixture.PriceProvider
            .Setup(x => x.GetPricePerUnitAsync(_listingId, DefaultCurrency.PLN, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(110m);

        var result = await fixture.Service.GetAsync(guestUserId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        Assert.Equal(110m, result.TotalChange);
        Assert.Equal(10m, result.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_WithUnsetUserId_ReturnsInsufficientDataWithoutReading()
    {
        var fixture = CreateFixture([], new Dictionary<long, decimal>(), new Dictionary<long, decimal>());

        var result = await fixture.Service.GetAsync(0, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.InsufficientData, result.Status);
        fixture.TransactionRepository.Verify(x => x.GetCapitalFlowInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Never);
        fixture.BondReader.Verify(x => x.GetValueRange(It.IsAny<int>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // A held fund in euros with fees, a fund sold inside the period, one asset on two exchanges and a dollar bond with the same
    // number as the first fund: each has its own row, and together they explain the whole change in value.
    [Fact]
    public async Task GetAsync_ReturnsOneRowPerInvestmentAndBondThatAddUpToTheTotals()
    {
        const long sold = 101, firstExchange = 102, secondExchange = 1102;
        var middle = _start.AddDays(100);
        var fixture = CreateFixture(
            [
                Flow(1, _start.AddDays(-5), InvestmentTransactionType.Buy, 2m, 90m, currency: "EUR"),
                Flow(2, _start.AddDays(-5), InvestmentTransactionType.Buy, 3m, 50m, listingId: sold),
                Flow(3, _start.AddDays(-5), InvestmentTransactionType.Buy, 1m, 10m, listingId: firstExchange),
                Flow(4, middle, InvestmentTransactionType.Buy, 1m, 100m, fee: 2m, currency: "EUR"),
                Flow(5, middle, InvestmentTransactionType.Sell, 3m, 45m, fee: 1m, listingId: sold),
                Flow(6, middle, InvestmentTransactionType.Buy, 1m, 20m, listingId: secondExchange),
            ],
            openingHoldings: new Dictionary<long, decimal> { [_listingId] = 2m, [sold] = 3m, [firstExchange] = 1m },
            endingHoldings: new Dictionary<long, decimal> { [_listingId] = 3m, [firstExchange] = 1m, [secondExchange] = 1m },
            bondRange: new OwnerLedgerRange([], [new OwnerLedgerPoint((int)_listingId, 7, middle, 1m)]));
        SetupBond(fixture, DefaultCurrency.USD, (int)_listingId);
        SetupPrices(fixture, _listingId, (_start, 400m), (middle, 500m), (_end, 660m));
        SetupPrices(fixture, sold, (_start, 50m));
        SetupPrices(fixture, firstExchange, (_start, 10m), (_end, 12m));
        SetupPrices(fixture, secondExchange, (_end, 21m));
        SetupRates(fixture, "EUR", (_start, 4m), (middle, 5m), (_end, 6m));
        SetupRates(fixture, "USD", (_start, 3m), (middle, 4m), (_end, 5m));

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                // Paid in 100 EUR * 5; a fee of 2 EUR * 5; FX 2 * 100 EUR * (5 - 4) + 3 * 110 EUR * (6 - 5). The rest of 1980 - 800 is price.
                new(_listingId, false, "Asset 100", 500m, 160m, -10m, 530m),
                new(sold, false, "Asset 101", -135m, -14m, -1m, 0m),
                new(firstExchange, false, "Asset 102", 20m, 3m, 0m, 0m),
                new(_listingId, true, "Bond", 400m, 0m, 0m, 100m),
            ],
            result.Rows.OrderBy(row => row.IsBond).ThenBy(row => row.Id));
        // Opening: 2 * 400 + 3 * 50 + 10. Closing: 3 * 660 + 12 + 21 + 100 USD * 5.
        Assert.Equal(2513m - 960m, result.TotalChange);
        Assert.Equal(785m, result.ExternalCashMovement);
        Assert.Equal(149m, result.MarketEffect);
        Assert.Equal(-11m, result.FeeEffect);
        Assert.Equal(630m, result.FxEffect);

        // Names come in one query, and a price is asked for once per listing and day.
        fixture.Listings.Verify(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Once);
        var priceRequests = fixture.PriceProvider.Invocations
            .Where(x => x.Method.Name == nameof(IInvestmentPriceProvider.GetPricePerUnitAsync))
            .Select(x => (x.Arguments[0], x.Arguments[2])).ToList();
        Assert.Equal(priceRequests.Distinct(), priceRequests);
        Assert.Equal(7, priceRequests.Count);
    }

    [Fact]
    public async Task GetAsync_PricesEveryDayOfTheForeignHoldingInOneRead()
    {
        var middle = _start.AddDays(100);
        var fixture = CreateFixture(
            [
                Flow(1, _start.AddDays(-5), InvestmentTransactionType.Buy, 1m, 90m, currency: "EUR"),
                Flow(2, middle, InvestmentTransactionType.Buy, 1m, 100m, currency: "EUR"),
            ],
            openingHoldings: Holdings(1m),
            endingHoldings: Holdings(2m));
        SetupRates(fixture, "EUR", (_start, 4m), (middle, 5m), (_end, 6m));
        fixture.PriceProvider
            .Setup(x => x.GetStoredPricesPerUnitAsync(It.IsAny<IReadOnlyCollection<(long, DateTime)>>(), DefaultCurrency.PLN, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<(long, DateTime)> requests, Currency _, CancellationToken _) =>
                requests.Distinct().ToDictionary(request => request, _ => 600m));

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, result.Status);
        // 1 * 600 / 5 * (5 - 4) + 2 * 600 / 6 * (6 - 5).
        Assert.Equal(320m, result.FxEffect);
        fixture.PriceProvider.Verify(
            x => x.GetStoredPricesPerUnitAsync(It.IsAny<IReadOnlyCollection<(long, DateTime)>>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()), Times.Once);
        fixture.PriceProvider.Verify(
            x => x.GetPricePerUnitAsync(It.IsAny<long>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_LeavesOutInvestmentsSoldBeforeThePeriod()
    {
        const long soldEarlier = 101;
        var fixture = CreateFixture(
            [
                Flow(1, _start.AddDays(-9), InvestmentTransactionType.Buy, 1m, 100m),
                Flow(2, _start.AddDays(-9), InvestmentTransactionType.Buy, 1m, 70m, listingId: soldEarlier),
                Flow(3, _start.AddDays(-2), InvestmentTransactionType.Sell, 1m, 80m, listingId: soldEarlier),
            ],
            openingHoldings: Holdings(1m),
            endingHoldings: Holdings(1m));
        SetupPrices(fixture, _listingId, (_start, 100m), (_end, 100m));

        var result = await fixture.Service.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        // A held investment stays even when nothing changed.
        Assert.Equal([new(_listingId, false, "Asset 100", 0m, 0m, 0m, 0m)], result.Rows);
    }

    // The second exchange of an asset has the number of the first one plus 1000.
    private static long AssetOf(long listingId) => listingId % 1000;

    private static void SetupPrices(Fixture fixture, long listingId, params (DateTime Date, decimal Price)[] prices)
    {
        foreach (var (date, price) in prices)
            fixture.PriceProvider
                .Setup(x => x.GetPricePerUnitAsync(listingId, DefaultCurrency.PLN, date, It.IsAny<CancellationToken>()))
                .ReturnsAsync(price);
    }

    private static void SetupRates(Fixture fixture, string source, params (DateTime Date, decimal? Rate)[] rates) =>
        fixture.CurrencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(currency => currency.ShortName == source), DefaultCurrency.PLN, _start, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. rates]);

    // A bond with unit value 100 whose calculation methods accrue nothing, so a pooled position is worth 100 per unit.
    private static void SetupBond(Fixture fixture, Currency currency, int bondId = 5) =>
        fixture.BondDetailsRepository
            .Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new BondDetails(
                "Bond",
                "Issuer",
                DateOnly.FromDateTime(_start),
                DateOnly.FromDateTime(_end.AddYears(1)),
                [new BondCalculationMethod
                {
                    DateOperator = DateOperator.UntilDate,
                    DateValue = _end.AddYears(1).ToString("yyyy-MM-dd"),
                    Rate = 0m,
                }],
                currency,
                BondType.InflationBond,
                100m)
            { Id = bondId }]);

    private static IInvestmentTransactionRepository.UserCapitalFlowInput Flow(
        long id,
        DateTime date,
        InvestmentTransactionType type,
        decimal quantity,
        decimal unitPrice,
        decimal? fee = null,
        string currency = "PLN",
        long listingId = _listingId) =>
        new(
            id,
            listingId,
            DateOnly.FromDateTime(date),
            type,
            quantity,
            unitPrice,
            fee,
            currency);

    private static Dictionary<long, decimal> Holdings(decimal quantity) =>
        new() { [_listingId] = quantity };

    private static IReadOnlyList<InvestmentHolding> ToHoldings(IReadOnlyDictionary<long, decimal> holdings) =>
        [.. holdings.Select(holding => new InvestmentHolding(holding.Key, "TICK", "Exchange", AssetType.ETF, holding.Value))];

    private static Fixture CreateFixture(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> transactions,
        IReadOnlyDictionary<long, decimal> openingHoldings,
        IReadOnlyDictionary<long, decimal> endingHoldings,
        OwnerLedgerRange? bondRange = null,
        int userId = _userId)
    {
        var bondReader = new Mock<IBondTransactionReader>();
        var transactionRepository = new Mock<IInvestmentTransactionRepository>();
        var priceProvider = new Mock<IInvestmentPriceProvider>();
        var bondDetailsRepository = new Mock<IBondDetailsRepository>();
        var currencyExchange = new Mock<ICurrencyExchangeService>();
        currencyExchange
            .Setup(x => x.GetExchangeRateAsync(
                It.IsAny<Currency>(),
                It.IsAny<Currency>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        priceProvider
            .Setup(x => x.GetStoredPricesPerUnitAsync(It.IsAny<IReadOnlyCollection<(long, DateTime)>>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<(long, DateTime), decimal>());
        bondReader
            .Setup(x => x.GetValueRange(userId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(bondRange ?? OwnerLedgerRange.Empty);
        transactionRepository
            .Setup(x => x.GetCapitalFlowInputsByUser(userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(transactions);
        transactionRepository
            .Setup(x => x.GetHoldingsByUserAsOf(userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long _, DateOnly asOf, CancellationToken _) =>
                ToHoldings(asOf < DateOnly.FromDateTime(_start) ? openingHoldings : endingHoldings));
        bondDetailsRepository
            .Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, CancellationToken _) =>
                [.. ids.Select(id => new AssetListing { Id = id, AssetId = AssetOf(id), Asset = new Asset { Id = AssetOf(id), Name = $"Asset {AssetOf(id)}" } })]);

        var service = new PortfolioReturnAttributionService(
            bondReader.Object,
            transactionRepository.Object,
            priceProvider.Object,
            listings.Object,
            new BondDashboardContext(bondDetailsRepository.Object),
            currencyExchange.Object);

        return new Fixture(service, priceProvider, currencyExchange, bondDetailsRepository, bondReader, transactionRepository, listings);
    }

    private sealed record Fixture(
        PortfolioReturnAttributionService Service,
        Mock<IInvestmentPriceProvider> PriceProvider,
        Mock<ICurrencyExchangeService> CurrencyExchange,
        Mock<IBondDetailsRepository> BondDetailsRepository,
        Mock<IBondTransactionReader> BondReader,
        Mock<IInvestmentTransactionRepository> TransactionRepository,
        Mock<IAssetListingRepository> Listings);
}