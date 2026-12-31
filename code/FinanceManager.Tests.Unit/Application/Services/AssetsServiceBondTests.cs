using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class AssetsServiceBondTests
{
    private static readonly DateTime _day = new(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<IBondDetailsRepository> _bondDetailsRepositoryMock = new();
    private readonly AssetsServiceBond _service;

    public AssetsServiceBondTests()
    {
        _bondDetailsRepositoryMock
            .Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<int> ids, CancellationToken _) => ids.Where(id => id != 99).Select(CreateDetails).ToList());
        _service = new AssetsServiceBond(
            _ledger,
            new BondDashboardContext(_bondDetailsRepositoryMock.Object),
            new BondUnrealizedGainLossCalculator(Mock.Of<ICurrencyExchangeService>()));
    }

    [Fact]
    public async Task GetEndAssetsDistribution_PoolsUnitsPerBondAcrossEntries_AndNamesTheBondNotAnAccount()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(2, _day.AddHours(8), 5m).Add(1, _day.AddHours(9), 2m);

        var distribution = await _service.GetEndAssetsDistribution(1, DefaultCurrency.PLN, _day.AddHours(12), TestContext.Current.CancellationToken);

        Assert.Equal([("Bond 1", 12m), ("Bond 2", 5m)], distribution.PerPosition.Select(x => (x.Name, x.Value)));
        // Bond values stay in the bond's own currency, and the row says which class it is.
        Assert.All(distribution.PerPosition, x => Assert.Equal(("Bond", "PLN"), (x.Kind, x.CurrencyCode)));
        var total = Assert.Single(distribution.PerType);
        Assert.Equal(("Bond", 17m), (total.Name, total.Value));
    }

    [Fact]
    public async Task GetEndAssetsDistribution_OmitsBondsSoldToZero_AndKeepsTheOthers()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(1, _day.AddHours(9), -10m).Add(2, _day.AddHours(8), 5m);

        var distribution = await _service.GetEndAssetsDistribution(1, DefaultCurrency.PLN, _day.AddHours(12), TestContext.Current.CancellationToken);

        Assert.Equal("Bond 2", Assert.Single(distribution.PerPosition).Name);
        Assert.Equal(5m, Assert.Single(distribution.PerType).Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task GetEndAssetsDistribution_MatchesDailyHistoryForLongHeldLotsAfterPartialSale(int yearsAfterDay)
    {
        var firstPurchase = _day.AddYears(-10);
        var secondPurchase = _day.AddYears(-3);
        var asOf = _day.AddYears(yearsAfterDay);
        var date = DateOnly.FromDateTime(asOf);
        var details = CreateDetails(1);
        details.UnitValue = 103.25m;
        details.CalculationMethods =
        [
            new() { Id = 1, DateOperator = DateOperator.UntilDate, DateValue = "2024-06-30", Rate = 0.0295m },
            new() { Id = 2, DateOperator = DateOperator.UntilDate, DateValue = "2020-02-29", Rate = 0.0531m },
        ];
        _bondDetailsRepositoryMock.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([details]);
        _ledger.Add(1, firstPurchase, 8.25m).Add(1, secondPurchase, 3.75m).Add(1, _day.AddDays(-1), -5.50m);

        var distribution = await _service.GetEndAssetsDistribution(1, DefaultCurrency.PLN, asOf, TestContext.Current.CancellationToken);

        var expected = BondEntry.GetPrice(DateOnly.FromDateTime(firstPurchase), 2.75m, date, details)[date]
            + BondEntry.GetPrice(DateOnly.FromDateTime(secondPurchase), 3.75m, date, details)[date];
        Assert.Equal(expected, Assert.Single(distribution.PerPosition).Value);
        Assert.Equal(expected, Assert.Single(distribution.PerType).Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public async Task DistributionAndDailySeries_KeepHealthyBondWhenAnotherHasNoUsableRate(string? dateValue)
    {
        var details = CreateDetails(1);
        details.CalculationMethods = dateValue is null
            ? []
            : [new() { DateOperator = DateOperator.UntilDate, DateValue = dateValue, Rate = 0.05m }];
        _bondDetailsRepositoryMock.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([details, CreateDetails(2)]);
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(2, _day.AddDays(-5), 5m);

        var distribution = await _service.GetEndAssetsDistribution(1, DefaultCurrency.PLN, _day, TestContext.Current.CancellationToken);
        Assert.Equal("Bond 2", Assert.Single(distribution.PerPosition).Name);
        var total = Assert.Single(distribution.PerType);
        Assert.Equal(5m, total.Value);
        Assert.Equal(["Bond 1"], total.MissingBonds);

        var series = await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(1));
        Assert.All(series, point =>
        {
            Assert.Equal(5m, point.Value);
            Assert.False(point.IsPriced);
            Assert.Equal(["Bond 1"], point.MissingBonds);
        });

        var instruments = await _service.GetUnrealizedGainLossPerInstrument(1, DefaultCurrency.PLN, _day);
        Assert.Equal(5m, Assert.Single(instruments, row => row.IsPriced).CurrentValue);
        var missing = Assert.Single(instruments, row => !row.IsPriced);
        Assert.True(missing.IsExcludedFromTotals);
        Assert.Null(missing.CurrentValue);
        Assert.Equal("Bond 1", missing.InstrumentName);

        var gain = Assert.Single(await _service.GetUnrealizedGainLossPerGroup(1, DefaultCurrency.PLN, _day));
        Assert.Equal(5m, gain.CurrentValue);
        Assert.Equal(5m, gain.CostBasis);
        Assert.Equal(1, gain.ExcludedInstrumentsCount);
        Assert.Equal("Bond 1", gain.MissingBondNames);
    }

    [Fact]
    public async Task GetEndAssetsDistribution_IsEmpty_WhenEveryBondIsSold()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(1, _day.AddHours(9), -10m);

        var distribution = await _service.GetEndAssetsDistribution(1, DefaultCurrency.PLN, _day.AddHours(12), TestContext.Current.CancellationToken);

        Assert.Empty(distribution.PerType);
        Assert.Empty(distribution.PerPosition);
        Assert.False(await _service.HasAssets(1));
    }

    [Fact]
    public async Task GetEndAssetsPerPositionAndPerType_MatchTheDistribution()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m);

        var perPosition = await _service.GetEndAssetsPerPosition(1, DefaultCurrency.PLN, _day).ToListAsync(TestContext.Current.CancellationToken);
        var perType = await _service.GetEndAssetsPerType(1, DefaultCurrency.PLN, _day).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(("Bond 1", 10m), (perPosition[0].Name, perPosition[0].Value));
        Assert.Equal(("Bond", 10m), (perType[0].Name, perType[0].Value));
    }

    [Fact]
    public async Task GetEndAssetsDistribution_AcceptsNegativeGuestIds_AndKeepsTheMissingDefinitionError()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m);
        Assert.NotEmpty((await _service.GetEndAssetsDistribution(-4, DefaultCurrency.PLN, _day, TestContext.Current.CancellationToken)).PerPosition);

        _ledger.Add(99, _day.AddDays(-5), 1m);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.GetEndAssetsDistribution(-4, DefaultCurrency.PLN, _day, TestContext.Current.CancellationToken));
        Assert.Equal("Bond valuation requires details for bond id 99.", error.Message);
    }

    [Fact]
    public async Task HasAssets_IsTrue_ForAHeldBond()
    {
        _ledger.Add(1, DateTime.UtcNow.AddDays(-1), 3m);

        Assert.True(await _service.HasAssets(1));
    }

    [Fact]
    public async Task GetAssetsTimeSeries_CarriesPooledHoldingsForwardEveryDay()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(2, _day.AddDays(1).AddHours(5), 5m);

        var result = await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(2));

        Assert.Equal([10m, 15m, 15m], result.Select(x => x.Value));
    }

    [Fact]
    public async Task GetAssetsTimeSeries_ShowsZeroOnceTheBondIsSold()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(1, _day.AddDays(1).AddHours(5), -10m);

        var result = await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(2));

        Assert.Equal([10m, 0m, 0m], result.Select(x => x.Value));
    }

    [Fact]
    public async Task GetAssetsTimeSeries_IsEmpty_WithoutAnyBondEntries_AndFiltersByInvestmentType()
    {
        Assert.Empty(await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(2)));

        _ledger.Add(1, _day, 1m);
        Assert.NotEmpty(await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(2), InvestmentType.Bond));
        Assert.Empty(await _service.GetAssetsTimeSeries(1, DefaultCurrency.PLN, _day, _day.AddDays(2), InvestmentType.Stock));
    }

    [Fact]
    public async Task GetUnrealizedGainLoss_PoolsEntriesPerBond_AndAggregatesIntoOneOwnerRow()
    {
        // Two entries of bond 1 (any account) pool into 12 units; bond 2 holds 5; bond 3 was sold to zero.
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(1, _day.AddHours(9), 2m).Add(2, _day.AddHours(8), 5m)
            .Add(3, _day.AddDays(-5), 4m).Add(3, _day.AddHours(7), -4m);

        var instruments = await _service.GetUnrealizedGainLossPerInstrument(-8, DefaultCurrency.PLN, _day.AddHours(12));
        var owner = Assert.Single(await _service.GetUnrealizedGainLossPerGroup(-8, DefaultCurrency.PLN, _day.AddHours(12)));

        Assert.Equal([("Bond 1", 12m), ("Bond 2", 5m)], instruments.Select(x => (x.InstrumentName, x.Quantity)));
        Assert.Equal("Bonds", owner.GroupName);
        Assert.Equal(17m, owner.CostBasis);
        Assert.Equal(17m, owner.CurrentValue);
        Assert.Equal(0, owner.ExcludedInstrumentsCount);
    }

    [Fact]
    public async Task GetUnrealizedGainLoss_ExcludesABondWithoutDefinition_FromTheOwnerTotals()
    {
        _ledger.Add(1, _day.AddDays(-5), 10m).Add(99, _day.AddDays(-5), 7m);

        var instruments = await _service.GetUnrealizedGainLossPerInstrument(1, DefaultCurrency.PLN, _day.AddHours(12));
        var owner = Assert.Single(await _service.GetUnrealizedGainLossPerGroup(1, DefaultCurrency.PLN, _day.AddHours(12)));

        Assert.True(instruments.Single(x => x.InstrumentId == "99").IsExcludedFromTotals);
        Assert.Equal(10m, owner.CostBasis);
        Assert.Equal(1, owner.ExcludedInstrumentsCount);
    }

    [Fact]
    public async Task GetUnrealizedGainLoss_IsEmpty_WhenNoBondIsHeld()
    {
        Assert.Empty(await _service.GetUnrealizedGainLossPerInstrument(1, DefaultCurrency.PLN, _day));
        Assert.Empty(await _service.GetUnrealizedGainLossPerGroup(1, DefaultCurrency.PLN, _day));
    }

    private static BondDetails CreateDetails(int id) => new(
        $"Bond {id}",
        "Issuer",
        new DateOnly(2023, 1, 1),
        new DateOnly(2030, 1, 1),
        [new BondCalculationMethod { Id = id, DateOperator = DateOperator.UntilDate, DateValue = "2030-01-01", Rate = 0m }],
        DefaultCurrency.PLN,
        BondType.InflationBond,
        1m)
    { Id = id };
}