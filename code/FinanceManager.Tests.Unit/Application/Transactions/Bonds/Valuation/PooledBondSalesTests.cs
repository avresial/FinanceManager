using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Transactions.Bonds.Valuation;

[Collection("Application")]
[Trait("Category", "Unit")]
public class PooledBondSalesTests
{
    private static readonly DateTime _purchase = new(2024, 1, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly _maturity = new(2025, 1, 1);

    // 5% a year on 3 units does not split evenly per unit, so an exact total shows the payout is the value the position lost.
    private readonly BondDetails _details = new(
        "Bond",
        "Issuer",
        new DateOnly(2023, 1, 1),
        _maturity,
        [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = "2025-01-01", Rate = 0.05m }],
        DefaultCurrency.PLN,
        BondType.InflationBond,
        100m)
    { Id = 1 };

    [Theory]
    [InlineData(200)] // sold while accruing
    [InlineData(700)] // redeemed after maturity
    public async Task GetPayouts_PartialSale_PaysWhatThePositionLoses_SoTheKeptUnitsKeepTheirAccruedValue(int saleOffset)
    {
        var saleDay = _purchase.Date.AddDays(saleOffset);
        var range = new OwnerLedgerRange([Opening(3m)], [new(1, 10, saleDay.AddHours(12), -1m)]);
        var (valuation, walk) = await CreateAsync(range, saleDay);
        var date = DateOnly.FromDateTime(saleDay);

        var payout = PooledBondSales.GetPayouts(range, Details, valuation)[10]!.Value;

        var before = valuation.ValueOn(walk.PositionAt(1, saleDay.AddTicks(-1))!, date);
        var kept = valuation.ValueOn(walk.PositionAt(1, saleDay.AddDays(1).AddTicks(-1))!, date);
        Assert.Equal(before, kept + payout);
        Assert.True(kept > 200m);
        Assert.True(payout > 100m);
    }

    [Fact]
    public async Task GetPayouts_SaleAcrossTwoLotsUsesFifoAndKeepsTheNewerAccrual()
    {
        var second = _purchase.AddDays(130);
        var sale = _purchase.AddDays(280);
        var range = new OwnerLedgerRange([Opening(2m)],
            [new(1, 1, second, 3m), new(1, 2, sale, -2.5m), new(1, 3, sale.AddHours(1), 1m)]);
        var (valuation, walk) = await CreateAsync(range, sale);
        var day = DateOnly.FromDateTime(sale);
        decimal Price(DateTime bought, decimal units) => BondEntry.GetPrice(DateOnly.FromDateTime(bought), units, day, _details)[day];

        var payouts = PooledBondSales.GetPayouts(range, Details, valuation);

        Assert.Equal(Price(_purchase, 2m) + Price(second, 3m) - Price(second, 2.5m), payouts[2]);
        Assert.Equal(Price(second, 2.5m), valuation.ValueOn(walk.PositionAt(1, sale)!, day));
        Assert.Equal(Price(second, 2.5m) + 100m, valuation.ValueOn(walk.PositionAt(1, sale.AddHours(2))!, day));
    }

    [Fact]
    public async Task GetPayouts_FullRedemptionInTwoSales_PaysTheWholePosition()
    {
        var saleDay = _purchase.Date.AddDays(700);
        var range = new OwnerLedgerRange([Opening(3m)], [new(1, 10, saleDay.AddHours(10), -1m), new(1, 11, saleDay.AddHours(11), -2m)]);
        var (valuation, walk) = await CreateAsync(range, saleDay);

        var payouts = PooledBondSales.GetPayouts(range, Details, valuation);

        var before = valuation.ValueOn(walk.PositionAt(1, saleDay.AddTicks(-1))!, DateOnly.FromDateTime(saleDay));
        Assert.Equal(before, payouts[10]!.Value + payouts[11]!.Value);
        Assert.Equal(0m, walk.PositionAt(1, saleDay.AddDays(1))!.Value);
    }

    [Fact]
    public async Task GetPayouts_UnitsBoughtThatDayPayTheirUnitValue()
    {
        var saleDay = _purchase.Date.AddDays(200);
        var range = new OwnerLedgerRange(
            [Opening(1m)],
            [new(1, 10, saleDay.AddHours(8), 2m), new(1, 11, saleDay.AddHours(12), -2m)]);
        var (valuation, _) = await CreateAsync(range, saleDay);
        var date = DateOnly.FromDateTime(saleDay);
        var heldValue = BondEntry.GetPrice(DateOnly.FromDateTime(_purchase), 1m, date, _details)[date];

        var payout = PooledBondSales.GetPayouts(range, Details, valuation)[11]!.Value;

        Assert.Equal(heldValue + 100m, payout);
    }

    private IReadOnlyDictionary<int, BondDetails> Details => new Dictionary<int, BondDetails> { [1] = _details };

    private static OwnerLedgerPosition Opening(decimal units) => new(1, units, _purchase, _purchase);

    private async Task<(PooledBondValuation Valuation, OwnerLedgerWalk Walk)> CreateAsync(OwnerLedgerRange range, DateTime through)
    {
        var repository = new Mock<IBondDetailsRepository>();
        repository.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([_details]);
        var context = new BondDashboardContext(repository.Object);
        var walk = OwnerLedgerWalk.ForBonds(range);
        await PooledBondValuation.LoadDetailsAsync(context, walk, TestContext.Current.CancellationToken);
        return (new PooledBondValuation(context, DateOnly.FromDateTime(through)), walk);
    }
}