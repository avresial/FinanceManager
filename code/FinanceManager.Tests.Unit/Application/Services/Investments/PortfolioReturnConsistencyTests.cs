using FinanceManager.Application.MoneyFlow.Balances;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Collection("Application")]
[Trait("Category", "Unit")]
public class PortfolioReturnConsistencyTests
{
    private const int _userId = 1;
    private const long _listingId = 100;
    private static readonly DateTime _start = new(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2023, 1, 5, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public async Task Returns_ExcludeTheEntireBondWithNoUsableRate(string? rateDate)
    {
        var ct = TestContext.Current.CancellationToken;
        var missing = AccruingBond(_end.AddYears(1));
        missing.Id = 6;
        missing.Currency = DefaultCurrency.USD;
        missing.Name = "Unavailable bond";
        missing.CalculationMethods = rateDate is null ? [] :
            [new() { DateOperator = DateOperator.UntilDate, DateValue = rateDate, Rate = .05m }];

        Fixture Portfolio(bool includeMissing)
        {
            var ledger = new InMemoryOwnerLedger().Add(5, _start.AddDays(-10), 2m);
            if (includeMissing)
                ledger.Add(6, _start.AddDays(-5), 1m).Add(6, _start.AddDays(1), 2m).Add(6, _start.AddDays(2), -1m);
            return CreateFixture([Flow(1, _start.AddDays(-1), InvestmentTransactionType.Buy, 10m, 100m)],
                10m, 10m, [(0, 100m), (4, 101m)], bonds: ledger,
                bondDetails: AccruingBond(_end.AddYears(1)), extraBond: includeMissing ? missing : null);
        }

        var baseline = Portfolio(false);
        var mixed = Portfolio(true);
        var expected = await baseline.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var actual = await mixed.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var twr = await mixed.TimeWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var mwr = await mixed.MoneyWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var expectedTwr = await baseline.TimeWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var expectedMwr = await baseline.MoneyWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        Assert.True(expected.IsAvailable && expectedTwr.IsAvailable && expectedMwr.IsAvailable);
        Assert.Equal(2, expected.Rows.Count);
        Assert.Multiple(
            () => Assert.Equal(expected.Status, actual.Status),
            () => Assert.Equal(expected.Rows, actual.Rows),
            () => Assert.Equal(expectedTwr.TotalReturn, twr.TotalReturn),
            () => Assert.Equal(expectedMwr.AnnualizedReturn, mwr.AnnualizedReturn));
        Assert.True(twr.IsAvailable && mwr.IsAvailable);
        Assert.Equal([missing.Name], actual.MissingBonds);
        Assert.Equal(actual.MissingBonds, twr.MissingBonds);
        Assert.Equal(actual.MissingBonds, mwr.MissingBonds);
    }

    [Fact]
    public async Task MissingRate_DoesNotConcealAnUncoveredSale()
    {
        var bond = AccruingBond(_end.AddYears(1));
        bond.CalculationMethods = [];
        var ledger = new InMemoryOwnerLedger().Add(5, _start, -1m).Add(5, _start.AddHours(1), 2m);
        var fixture = CreateFixture([Flow(1, _start.AddDays(-1), InvestmentTransactionType.Buy, 10m, 100m)],
            10m, 10m, [(0, 100m), (4, 101m)], bonds: ledger, bondDetails: bond);

        var result = await fixture.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(PortfolioReturnAttributionStatus.Unavailable, result.Status);
        Assert.Empty(result.MissingBonds);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public async Task Returns_RequireReadableRatesOnlyThroughTheSaleDay(int saleDay, bool included)
    {
        var bond = AccruingBond(_end.AddYears(1));
        bond.CalculationMethods = [
            new() { DateValue = "2023-01-02", Rate = .05m },
            new() { DateValue = "unreadable", Rate = .05m },
        ];
        var ledger = new InMemoryOwnerLedger().Add(5, _start.AddDays(-5), 1m).Add(5, _start.AddDays(saleDay), -1m);
        var fixture = CreateFixture([], 0m, 0m, [(0, 1m)], bonds: ledger, bondDetails: bond);

        var result = await fixture.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(included, result.IsAvailable);
        if (included) Assert.Empty(result.MissingBonds);
        else Assert.Equal([bond.Name], result.MissingBonds);
    }

    [Fact]
    public async Task Returns_NameTheOnlyBondWhenItHasNoRates()
    {
        var ct = TestContext.Current.CancellationToken;
        var missing = AccruingBond(_end.AddYears(1));
        missing.Id = 6;
        missing.CalculationMethods = [];
        var only = CreateFixture([], 0m, 0m, [(0, 1m)], bonds: new InMemoryOwnerLedger().Add(6, _start, 1m), bondDetails: missing);
        var attributionOnly = await only.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var twrOnly = await only.TimeWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var mwrOnly = await only.MoneyWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        Assert.False(attributionOnly.IsAvailable);
        Assert.False(twrOnly.IsAvailable);
        Assert.False(mwrOnly.IsAvailable);
        Assert.Equal([missing.Name], attributionOnly.MissingBonds);
        Assert.Equal([missing.Name], twrOnly.MissingBonds);
        Assert.Equal([missing.Name], mwrOnly.MissingBonds);
    }

    [Fact]
    public async Task GetAsync_AllReturnServicesAgreeAcrossLossContributionGainAndWithdrawal()
    {
        var transactions = new[]
        {
            Flow(0, _start.AddDays(-1), InvestmentTransactionType.Buy, 10m, 90m),
            Flow(1, _start.AddDays(2), InvestmentTransactionType.Buy, 20m, 50m),
            Flow(2, _end, InvestmentTransactionType.Sell, 10m, 60m),
        };
        var fixture = CreateFixture(
            transactions,
            openingQuantity: 10m,
            endingQuantity: 20m,
            prices: [(0, 100m), (1, 50m), (2, 50m), (3, 60m), (4, 60m)]);

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.Equal(-0.4m, timeWeighted.TotalReturn);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.NotNull(moneyWeighted.AnnualizedReturn);
        Assert.InRange(
            Math.Abs((decimal)EvaluateNpv(
                [(_start, -1_000m), (_start.AddDays(2), -1_000m), (_end, 1_800m)],
                _start,
                (double)moneyWeighted.AnnualizedReturn.Value)),
            0m,
            0.01m);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, attribution.Status);
        Assert.Equal(200m, attribution.TotalChange);
        Assert.Equal(400m, attribution.ExternalCashMovement);
        Assert.Equal(-200m, attribution.MarketEffect);
        Assert.Equal(0m, attribution.FeeEffect);
        Assert.Equal(0m, attribution.FxEffect);
        Assert.Equal(
            attribution.TotalChange,
            attribution.ExternalCashMovement
            + attribution.MarketEffect
            + attribution.FeeEffect
            + attribution.FxEffect);

        fixture.TransactionRepository.Verify(repository => repository.GetValuationInputsByUser(
            _userId,
            DateOnly.FromDateTime(_start),
            DateOnly.FromDateTime(_end),
            It.IsAny<CancellationToken>()), Times.Once);
        fixture.TransactionRepository.Verify(repository => repository.GetHoldingsByUserAsOf(
            _userId,
            DateOnly.FromDateTime(_start).AddDays(-1),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        fixture.TransactionRepository.Verify(repository => repository.GetHoldingsByUserAsOf(
            _userId,
            DateOnly.FromDateTime(_end),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
        fixture.TransactionRepository.Verify(repository => repository.GetCapitalFlowInputsByUser(
            _userId,
            DateOnly.FromDateTime(_end),
            It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task GetAsync_LargeLateContributionCanMakeXirrPositiveWhileTwrIsNegative()
    {
        var end = _start.AddDays(30);
        const double expectedXirr = 2.0318d;
        const decimal endingPrice = 96.18m;
        var discountFactor = Math.Pow(1d + expectedXirr, 15d / 365d);
        var contribution = (decimal)((1_000d * discountFactor * discountFactor - 961.8d)
                                     / (1.20225d - discountFactor));
        var contributionQuantity = contribution / 80m;
        var fixture = CreateFixture(
            [Flow(1, _start.AddDays(15), InvestmentTransactionType.Buy, contributionQuantity, 80m)],
            openingQuantity: 10m,
            endingQuantity: 10m + contributionQuantity,
            prices: [(0, 100m), (1, 80m), (15, 80m), (30, endingPrice)],
            end: end);

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var endingValue = (10m + contributionQuantity) * endingPrice;
        var cashFlows = new[]
        {
            (_start, -1_000m),
            (_start.AddDays(15), -contribution),
            (end, endingValue),
        };

        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.Equal(-0.0382m, timeWeighted.TotalReturn);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.NotNull(moneyWeighted.AnnualizedReturn);
        Assert.Equal((decimal)expectedXirr, moneyWeighted.AnnualizedReturn!.Value, precision: 6);
        Assert.True(moneyWeighted.AnnualizedReturn > 0m);
        Assert.InRange(
            Math.Abs((decimal)EvaluateNpv(cashFlows, _start, (double)moneyWeighted.AnnualizedReturn.Value)),
            0m,
            0.01m);

        Assert.Equal(PortfolioReturnAttributionStatus.Available, attribution.Status);
        Assert.Equal(endingValue - 1_000m, attribution.TotalChange);
        Assert.Equal(contribution, attribution.ExternalCashMovement);
        Assert.Equal(attribution.TotalChange - contribution, attribution.MarketEffect);
        Assert.Equal(
            attribution.TotalChange,
            attribution.ExternalCashMovement
            + attribution.MarketEffect
            + attribution.FeeEffect
            + attribution.FxEffect);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(365)]
    public async Task GetAsync_NoFlowsAnnualizesElapsedDaysRatherThanInclusiveDateCount(int elapsedDays)
    {
        var end = _start.AddDays(elapsedDays);
        var fixture = CreateFixture(
            // The opening 10 units come from a trade before the period, so there is no flow inside it.
            [Flow(1, _start.AddDays(-1), InvestmentTransactionType.Buy, 10m, 90m)],
            openingQuantity: 10m,
            endingQuantity: 10m,
            prices: [(0, 100m), (elapsedDays, 110m)],
            end: end);

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);

        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.Equal(0.1m, timeWeighted.TotalReturn);
        Assert.Equal((decimal)(Math.Pow(1.1d, 365d / elapsedDays) - 1d), moneyWeighted.AnnualizedReturn!.Value, precision: 8);
        Assert.InRange(
            Math.Abs((decimal)EvaluateNpv(
                [(_start, -1_000m), (end, 1_100m)],
                _start,
                (double)moneyWeighted.AnnualizedReturn!.Value)),
            0m,
            0.0001m);
    }

    [Fact]
    public async Task GetAsync_IncludesOpeningDayBuyAndClosingDayWithdrawalInAllThreeServices()
    {
        var end = _start.AddDays(30);
        var fixture = CreateFixture(
            [Flow(1, _start, InvestmentTransactionType.Buy, 5m, 100m),
             Flow(2, end, InvestmentTransactionType.Sell, 5m, 110m)],
            openingQuantity: 10m,
            endingQuantity: 10m,
            prices: [(0, 100m), (29, 110m), (30, 110m)],
            end: end);

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, end, TestContext.Current.CancellationToken);

        Assert.Equal(0.1m, timeWeighted.TotalReturn);
        Assert.Equal((decimal)(Math.Pow(1.1d, 365d / 30d) - 1d), moneyWeighted.AnnualizedReturn!.Value, precision: 8);
        Assert.Equal(100m, attribution.TotalChange);
        Assert.Equal(-50m, attribution.ExternalCashMovement);
        Assert.Equal(150m, attribution.MarketEffect);
    }

    // One unit of 100 accrues 0.1 a day for 100 days and is worth 110 when the range opens, then it is redeemed on day 2.
    [Theory]
    [InlineData(-200, -100, 110)] // matured before the range: flat at 110
    [InlineData(-100, 1000, 110.2)] // sold before maturity: still accruing
    public async Task GetAsync_BooksABondRedemptionAtTheAccruedValueInAllThreeServices(int anchorOffset, int maturityOffset, double payout)
    {
        var proceeds = Math.Round((decimal)payout, 4);
        var ledger = new InMemoryOwnerLedger()
            .Add(5, _start.AddDays(anchorOffset), 1m)
            .Add(5, _start.AddDays(2), -1m);
        var fixture = CreateFixture(
            [], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)],
            bonds: ledger, bondDetails: AccruingBond(_start.AddDays(maturityOffset)));

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.Equal(proceeds / 110m - 1m, timeWeighted.TotalReturn!.Value, precision: 8);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.InRange(
            Math.Abs(EvaluateNpv([(_start, -110m), (_start.AddDays(2), proceeds)], _start, (double)moneyWeighted.AnnualizedReturn!.Value)),
            0d,
            0.0001d);
        Assert.Equal(PortfolioReturnAttributionStatus.Available, attribution.Status);
        Assert.Equal(-110m, attribution.TotalChange);
        Assert.Equal(-proceeds, attribution.ExternalCashMovement);
        Assert.Equal(proceeds - 110m, attribution.MarketEffect);
    }

    // Two units worth 110 each when the range opens; one is redeemed on day 2 and the other keeps its accrued value (#1253).
    // Before, the kept unit restarted at 100: a false loss of 10 (TWR -4.55%).
    [Theory]
    [InlineData(-200, -100, 110, 110)] // matured before the range: flat, so no return
    [InlineData(-100, 1000, 110.2, 110.4)] // sold before maturity: the kept unit keeps accruing 0.1 a day
    public async Task GetAsync_APartialBondSaleKeepsTheAccruedValueOfTheUnitsLeftInAllThreeServices(
        int anchorOffset, int maturityOffset, double payout, double closing)
    {
        var proceeds = Math.Round((decimal)payout, 4);
        var closingValue = Math.Round((decimal)closing, 4);
        var ledger = new InMemoryOwnerLedger()
            .Add(5, _start.AddDays(anchorOffset), 2m)
            .Add(5, _start.AddDays(2), -1m);
        var fixture = CreateFixture(
            [], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)],
            bonds: ledger, bondDetails: AccruingBond(_start.AddDays(maturityOffset)));

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        // The per-unit value is untouched by the sale, so TWR is the kept unit's growth over the range.
        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.Equal(closingValue / 110m - 1m, timeWeighted.TotalReturn!.Value, precision: 8);
        Assert.True(timeWeighted.TotalReturn >= 0m);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.True(moneyWeighted.AnnualizedReturn >= 0m);
        Assert.InRange(
            Math.Abs(EvaluateNpv(
                [(_start, -220m), (_start.AddDays(2), proceeds), (_end, closingValue)], _start, (double)moneyWeighted.AnnualizedReturn!.Value)),
            0d,
            0.0001d);
        Assert.Equal(PortfolioReturnAttributionStatus.Available, attribution.Status);
        Assert.Equal(closingValue - 220m, attribution.TotalChange);
        Assert.Equal(-proceeds, attribution.ExternalCashMovement);
        Assert.Equal(closingValue + proceeds - 220m, attribution.MarketEffect);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task GetAsync_ToppingUpABondPreservesEarlierAccrualAcrossAllReturns(bool matured, bool sellFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        var topUp = _start.AddDays(2);
        var ledger = new InMemoryOwnerLedger().Add(5, _start.AddDays(matured ? -200 : -100), 2m);
        if (sellFirst) ledger.Add(5, topUp, -1m);
        ledger.Add(5, topUp, 1m);
        var fixture = CreateFixture([], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)],
            bonds: ledger, bondDetails: AccruingBond(_start.AddDays(matured ? -100 : 1000)));

        var timeWeighted = await fixture.TimeWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);
        var attribution = await fixture.Attribution.GetAsync(_userId, DefaultCurrency.PLN, _start, _end, ct);

        var proceeds = sellFirst ? (matured ? 110m : 110.2m) : 0m;
        var closing = (sellFirst ? 1m : 2m) * (matured ? 110m : 110.4m) + (matured ? 100m : 100.2m);
        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
        Assert.True(matured ? timeWeighted.TotalReturn == 0m : timeWeighted.TotalReturn > 0m);
        Assert.Equal(MoneyWeightedReturnStatus.Available, moneyWeighted.Status);
        Assert.InRange(Math.Abs(EvaluateNpv([(_start, -220m), (topUp, proceeds - 100m), (_end, closing)],
            _start, (double)moneyWeighted.AnnualizedReturn!.Value)), 0d, 0.0001d);
        Assert.Equal(PortfolioReturnAttributionStatus.Available, attribution.Status);
        Assert.Equal(closing - 220m, attribution.TotalChange);
        Assert.Equal(100m - proceeds, attribution.ExternalCashMovement);
        Assert.Equal(closing - 320m + proceeds, attribution.MarketEffect);
    }

    [Fact]
    public async Task GetAsync_PartialBondSaleAtTheUnitValue_StaysAvailable()
    {
        // Sold the day it was bought: nothing has accrued, so the kept unit is valued correctly.
        var ledger = new InMemoryOwnerLedger()
            .Add(5, _start.AddDays(2).AddHours(9), 2m)
            .Add(5, _start.AddDays(2).AddHours(16), -1m);
        var fixture = CreateFixture(
            [], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)],
            bonds: ledger, bondDetails: AccruingBond(_start.AddDays(1000)));

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(TimeWeightedReturnStatus.Available, timeWeighted.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a purchase later that day must not cover the earlier sale
    public async Task GetAsync_IsUnavailableWhenMoreBondUnitsAreSoldThanWereHeld(bool boughtLaterThatDay)
    {
        var ledger = new InMemoryOwnerLedger()
            .Add(5, _start.AddDays(-10), 1m)
            .Add(5, _start.AddDays(2).AddHours(9), -2m);
        if (boughtLaterThatDay) ledger.Add(5, _start.AddDays(2).AddHours(16), 1m);
        var fixture = CreateFixture(
            [], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)],
            bonds: ledger, bondDetails: AccruingBond(_start.AddDays(1000)));

        var timeWeighted = await fixture.TimeWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var moneyWeighted = await fixture.MoneyWeighted.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(TimeWeightedReturnStatus.Unavailable, timeWeighted.Status);
        Assert.Equal(MoneyWeightedReturnStatus.Unavailable, moneyWeighted.Status);
        Assert.Equal(PortfolioReturnAttributionStatus.Unavailable, attribution.Status);
    }

    [Fact]
    public async Task BondRedemption_IsTheSameCashFlowInAttributionAndTheDashboard()
    {
        var ledger = new InMemoryOwnerLedger()
            .Add(5, _start.AddDays(-200), 1m)
            .Add(5, _start.AddDays(2), -1m);
        var bond = AccruingBond(_start.AddDays(-100));
        var fixture = CreateFixture(
            [], openingQuantity: 0m, endingQuantity: 0m, prices: [(0, 1m)], bonds: ledger, bondDetails: bond);
        var bondDetailsRepository = new Mock<IBondDetailsRepository>();
        bondDetailsRepository.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([bond]);
        var balances = new BondBalanceService(ledger, new BondDashboardContext(bondDetailsRepository.Object), Mock.Of<ICurrencyExchangeService>(),
            new MoneyFlowRateCache(Mock.Of<ICurrencyExchangeService>()), NullLogger<BondBalanceService>.Instance);

        var attribution = await fixture.Attribution.GetAsync(
            _userId, DefaultCurrency.PLN, _start, _end, TestContext.Current.CancellationToken);
        var netCashFlow = await balances.GetNetCashFlow(_userId, DefaultCurrency.PLN, _start, _end, cancellationToken: TestContext.Current.CancellationToken);
        var capital = await balances.GetCapital(_userId, DefaultCurrency.PLN, _start, _end);

        Assert.Equal(-110m, attribution.ExternalCashMovement);
        Assert.Equal(attribution.ExternalCashMovement, netCashFlow.Sum(x => x.Value));
        // Capital still tracks principal.
        var principal = capital.OrderBy(x => x.DateTime).Select(x => x.Value).ToList();
        Assert.Equal(100m, principal[0]);
        Assert.Equal(0m, principal[^1]);
    }

    private static BondDetails AccruingBond(DateTime maturity) => new(
        "Bond",
        "Issuer",
        new DateOnly(2022, 1, 1),
        DateOnly.FromDateTime(maturity),
        [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = maturity.ToString("yyyy-MM-dd"), Rate = 0.365m }],
        DefaultCurrency.PLN,
        BondType.InflationBond,
        100m)
    { Id = 5 };

    private static IInvestmentTransactionRepository.UserCapitalFlowInput Flow(
        long id,
        DateTime date,
        InvestmentTransactionType type,
        decimal quantity,
        decimal unitPrice) =>
        new(id, _listingId, DateOnly.FromDateTime(date), type, quantity, unitPrice, null, "PLN");

    private static Fixture CreateFixture(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> transactions,
        decimal openingQuantity,
        decimal endingQuantity,
        (int Day, decimal Value)[] prices,
        DateTime? end = null,
        IBondTransactionReader? bonds = null,
        BondDetails? bondDetails = null,
        BondDetails? extraBond = null)
    {
        var rangeEnd = end ?? _end;
        var bondReader = new Mock<IBondTransactionReader>();
        var transactionRepository = new Mock<IInvestmentTransactionRepository>();
        var priceProvider = new Mock<IInvestmentPriceProvider>();
        priceProvider
            .Setup(x => x.GetStoredPricesPerUnitAsync(It.IsAny<IReadOnlyCollection<(long, DateTime)>>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<(long, DateTime), decimal>());
        var bondDetailsRepository = new Mock<IBondDetailsRepository>();
        var currencyExchange = new Mock<ICurrencyExchangeService>();
        var orderedPrices = prices.OrderBy(price => price.Day).ToArray();
        var priceSeries = Enumerable
            .Range(0, (rangeEnd.Date - _start.Date).Days + 1)
            .ToDictionary(
                offset => _start.AddDays(offset),
                offset => orderedPrices.Last(price => price.Day <= offset).Value);

        bondReader
            .Setup(repository => repository.GetValueRange(
                _userId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(OwnerLedgerRange.Empty);
        transactionRepository
            .Setup(repository => repository.GetCapitalFlowInputsByUser(
                _userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(transactions);
        transactionRepository
            .Setup(repository => repository.GetValuationInputsByUser(
                _userId, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs(
                [new(_listingId, openingQuantity)],
                transactions
                    .Where(transaction => transaction.TradeDate >= DateOnly.FromDateTime(_start)
                                          && transaction.TradeDate <= DateOnly.FromDateTime(rangeEnd))
                    .Select(transaction => new IInvestmentTransactionRepository.UserValuationTradeInput(
                        transaction.AssetListingId,
                        transaction.TradeDate,
                        transaction.Type == InvestmentTransactionType.Buy ? transaction.Quantity : -transaction.Quantity))
                    .ToList()));
        transactionRepository
            .Setup(repository => repository.GetHoldingsByUserAsOf(
                _userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long _, DateOnly asOf, CancellationToken _) =>
                asOf < DateOnly.FromDateTime(_start)
                    ? Holdings(openingQuantity)
                    : Holdings(endingQuantity));
        bondDetailsRepository
            .Setup(repository => repository.GetByIdsAsync(
                It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(bondDetails is null ? [] : extraBond is null ? [bondDetails] : [bondDetails, extraBond]);
        currencyExchange
            .Setup(service => service.GetExchangeRateAsync(
                It.IsAny<Currency>(),
                It.IsAny<Currency>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        priceProvider
            .Setup(provider => provider.GetPricePerUnitSeriesAsync(
                It.Is<IReadOnlyList<long>>(ids => ids.Count == 1 && ids[0] == _listingId),
                DefaultCurrency.PLN,
                _start,
                rangeEnd,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>> { [_listingId] = priceSeries });
        priceProvider
            .Setup(provider => provider.GetPricePerUnitAsync(
                _listingId,
                DefaultCurrency.PLN,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((long _, Currency _, DateTime date, CancellationToken _) => priceSeries[date.Date]);

        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, CancellationToken _) =>
                [.. ids.Select(id => new AssetListing { Id = id, AssetId = id, Asset = new Asset { Id = id, Name = $"Asset {id}" } })]);

        return new Fixture(
            new PortfolioTimeWeightedReturnService(
                bonds ?? bondReader.Object,
                transactionRepository.Object,
                priceProvider.Object,
                new BondDashboardContext(bondDetailsRepository.Object),
                currencyExchange.Object),
            new PortfolioMoneyWeightedReturnService(
                bonds ?? bondReader.Object,
                transactionRepository.Object,
                priceProvider.Object,
                new BondDashboardContext(bondDetailsRepository.Object),
                currencyExchange.Object),
            new PortfolioReturnAttributionService(
                bonds ?? bondReader.Object,
                transactionRepository.Object,
                priceProvider.Object,
                listings.Object,
                new BondDashboardContext(bondDetailsRepository.Object),
                currencyExchange.Object),
            transactionRepository);
    }

    // Like the repository, a listing with no units is not a holding.
    private static IReadOnlyList<InvestmentHolding> Holdings(decimal quantity) =>
        quantity == 0m ? [] : [new InvestmentHolding(_listingId, "TICK", "Exchange", AssetType.ETF, quantity)];

    private static double EvaluateNpv(
        IReadOnlyList<(DateTime Date, decimal Amount)> flows,
        DateTime baseDate,
        double annualizedRate) =>
        flows.Sum(flow => (double)flow.Amount
                          / Math.Pow(1d + annualizedRate, (flow.Date - baseDate).TotalDays / 365d));

    private sealed record Fixture(
        PortfolioTimeWeightedReturnService TimeWeighted,
        PortfolioMoneyWeightedReturnService MoneyWeighted,
        PortfolioReturnAttributionService Attribution,
        Mock<IInvestmentTransactionRepository> TransactionRepository);
}