using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class BondBalanceServiceTests
{
    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<IBondDetailsRepository> _bondDetailsRepositoryMock = new();
    private readonly Mock<ICurrencyExchangeService> _currencyExchangeServiceMock = new();
    private readonly MoneyFlowRateCache _rateCache;
    private readonly BondBalanceService _service;

    public BondBalanceServiceTests()
    {
        _rateCache = new MoneyFlowRateCache(_currencyExchangeServiceMock.Object);
        _service = new BondBalanceService(
            _ledger,
            new BondDashboardContext(_bondDetailsRepositoryMock.Object),
            _currencyExchangeServiceMock.Object,
            _rateCache,
            NullLogger<BondBalanceService>.Instance);
    }

    // Without an account filter the balances pool the owner's entries per bond definition.
    [Fact]
    public async Task GetClosingBalance_Unfiltered_PoolsUnitsAcrossEntriesAndShowsZeroAfterASale()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start.AddDays(-3), 100).Add(1, start.AddHours(8), 20).Add(1, start.AddDays(2).AddHours(8), -120);
        SetupDetails(CreateDetails(start, start.AddDays(3), DefaultCurrency.PLN));

        var result = await _service.GetClosingBalance(1, DefaultCurrency.PLN, start, start.AddDays(3), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([12000m, 12000m, 0m, 0m], result.Select(x => x.Value));
    }

    [Fact]
    public async Task GetClosingBalance_Unfiltered_IsEmpty_WithoutBondEntries()
    {
        Assert.Empty(await _service.GetClosingBalance(1, DefaultCurrency.PLN, new DateTime(2024, 1, 1), new DateTime(2024, 1, 3), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetNetCashFlow_Unfiltered_SignsTheUnitMovementsOfEveryBond()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start, 100).Add(1, start.AddDays(1), -50);
        SetupDetails(CreateDetails(start, start.AddDays(1), DefaultCurrency.PLN));

        var result = await _service.GetNetCashFlow(1, DefaultCurrency.PLN, start, start.AddDays(1), cancellationToken: TestContext.Current.CancellationToken);
        var inflow = await _service.GetInflow(1, DefaultCurrency.PLN, start, start.AddDays(1));
        var outflow = await _service.GetOutflow(-1, DefaultCurrency.PLN, start, start.AddDays(1));

        Assert.Equal([10000m, -5000m], result.Select(x => x.Value));
        Assert.Equal(10000m, Assert.Single(inflow).Value);
        Assert.Equal(-5000m, Assert.Single(outflow).Value);
    }

    // Both legs are converted at the posting-date rate, so a USD bond bought from USD cash nets to zero in PLN.
    [Fact]
    public async Task GetNetCashFlow_ForeignBondBoughtFromCashOfTheSameCurrency_NetsToZeroAfterConversion()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start, 1);
        var cash = new InMemoryOwnerLedger().Add(DefaultCurrency.USD.Id, start, -100);
        SetupDetails(CreateDetails(start, start, DefaultCurrency.USD));
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 4m)]);
        var balances = new BalanceService([CreateCashService(cash), _service]);

        var bondLeg = await _service.GetNetCashFlow(1, DefaultCurrency.PLN, start, start, cancellationToken: TestContext.Current.CancellationToken);
        var result = await balances.GetNetCashFlow(1, DefaultCurrency.PLN, start, start, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(400m, Assert.Single(bondLeg).Value);
        Assert.Equal(0m, Assert.Single(result).Value);
    }

    [Fact]
    public async Task GetNetCashFlow_BondBoughtFromCashOfTheSettingsCurrency_NetsToZero()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start, 1);
        var cash = new InMemoryOwnerLedger().Add(DefaultCurrency.PLN.Id, start, -100);
        SetupDetails(CreateDetails(start, start, DefaultCurrency.PLN));
        var balances = new BalanceService([CreateCashService(cash), _service]);

        var result = await balances.GetNetCashFlow(1, DefaultCurrency.PLN, start, start, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0m, Assert.Single(result).Value);
        _currencyExchangeServiceMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetNetCashFlow_ForeignBondWithoutAnyRate_IsLeftOut()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start, 1);
        SetupDetails(CreateDetails(start, start, DefaultCurrency.USD));
        _currencyExchangeServiceMock
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        Assert.Empty(await _service.GetNetCashFlow(1, DefaultCurrency.PLN, start, start, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetCapital_Unfiltered_CarriesOpeningUnits_CombinesSameDayEntries_AndExcludesInterest()
    {
        DateTime start = new(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start.AddDays(-1), 10).Add(1, start, 2).Add(1, start.AddHours(1), 1).Add(1, start.AddDays(1), -5);
        SetupDetails(CreateDetails(start, start.AddDays(2), DefaultCurrency.PLN));

        var result = await _service.GetCapital(1, DefaultCurrency.PLN, start, start.AddDays(2));

        Assert.Equal([1_300m, 800m, 800m], result.Select(x => x.Value));
    }

    [Fact]
    public async Task GetCapital_Unfiltered_IgnoresABondBoughtAndFullySoldBeforeTheRange()
    {
        DateTime start = new(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start.AddDays(-9), 10).Add(1, start.AddDays(-5), -10);
        // The closed bond's definition is gone; a bond with no units must not need it.
        SetupDetails();

        Assert.Empty(await _service.GetCapital(1, DefaultCurrency.PLN, start, start.AddDays(2)));
    }

    [Fact]
    public async Task GetClosingBalance_Unfiltered_KeepsTheMissingDefinitionError()
    {
        DateTime start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(1, start, 1);
        SetupDetails();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.GetClosingBalance(1, DefaultCurrency.PLN, start, start, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("Bond valuation requires details for bond id 1.", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public async Task ClosingBalance_IncludesCashAndHealthyBondsWhenABondHasNoUsableRate(string? dateValue)
    {
        DateTime date = new(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        var missing = CreateDetails(date.AddDays(-5), date, DefaultCurrency.PLN);
        missing.Name = "Unavailable bond";
        missing.CalculationMethods = dateValue is null
            ? []
            : [new() { DateOperator = DateOperator.UntilDate, DateValue = dateValue, Rate = 0.05m }];
        var healthy = CreateDetails(date.AddDays(-5), date, DefaultCurrency.PLN);
        healthy.Id = 2;
        SetupDetails(missing, healthy);
        _ledger.Add(1, date.AddDays(-5), 1m).Add(2, date.AddDays(-5), 2m);
        var cash = new InMemoryOwnerLedger().Add(DefaultCurrency.PLN.Id, date.AddDays(-5), 50m);
        var closing = new BalanceService([CreateCashService(cash), _service]);

        var series = await closing.GetClosingBalance(1, DefaultCurrency.PLN, date, date.AddDays(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.All(series, point =>
        {
            Assert.Equal(250m, point.Value);
            Assert.False(point.IsPriced);
            Assert.Equal(["Unavailable bond"], point.MissingBonds);
        });
        Assert.Equal(2, series.Count);
    }

    private CurrencyBalanceService CreateCashService(InMemoryOwnerLedger cash) =>
        new(cash, CurrencyBalanceServiceTests.CreateCurrencyRepository(DefaultCurrency.PLN, DefaultCurrency.USD),
            _rateCache, NullLogger<CurrencyBalanceService>.Instance);

    private void SetupDetails(params BondDetails[] details) =>
        _bondDetailsRepositoryMock.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(details);

    private static BondDetails CreateDetails(DateTime startDate, DateTime endDate, Currency currency) =>
        new(
            "Bond",
            "Issuer",
            DateOnly.FromDateTime(startDate),
            DateOnly.FromDateTime(endDate.AddYears(1)),
            [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = endDate.AddYears(1).ToString("yyyy-MM-dd"), Rate = 0 }],
            currency,
            BondType.InflationBond,
            100m)
        {
            Id = 1
        };
}