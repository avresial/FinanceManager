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
public class PooledBondValuationTests
{
    private static readonly DateOnly _anchor = new(2024, 1, 1);

    private readonly BondDetails _details = CreateDetails(1, 100m, 0.05m);
    private readonly BondDashboardContext _context;

    public PooledBondValuationTests() => _context = new BondDashboardContext(MockRepository());

    private static OwnerLedgerPosition Position(decimal units, DateOnly anchor, int bondId = 1) =>
        new(bondId, units, anchor.ToDateTime(new TimeOnly(9, 30), DateTimeKind.Utc), anchor.ToDateTime(new TimeOnly(9, 30), DateTimeKind.Utc));

    [Fact]
    public async Task ValueOn_AccruesASingleLotFromItsPurchase()
    {
        var position = Position(3m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var date = _anchor.AddDays(40);

        var value = new PooledBondValuation(_context, date).ValueOn(position, date);

        Assert.Equal(BondEntry.GetPrice(_anchor, 3m, date, _details)[date], value);
        Assert.True(value > 3m * 100m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    [InlineData(400)]
    public async Task TryValueOnDay_PricesTheDayAsALongerHistoryDoes(int offset)
    {
        var position = Position(3m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var date = _anchor.AddDays(offset);
        var historyEnd = date.AddDays(30);

        var priced = new PooledBondValuation(_context, historyEnd).TryValueOnDay(position, date, out var value);

        Assert.True(priced);
        Assert.Equal(BondEntry.GetPrice(_anchor, 3m, historyEnd, _details)[date], value);
    }

    [Fact]
    public async Task TryValueOn_PreservesAnEarlierPriceWhenALaterRateIsUnreadable()
    {
        _details.CalculationMethods =
        [
            new() { DateOperator = DateOperator.UntilDate, DateValue = _anchor.AddDays(2).ToString("yyyy-MM-dd"), Rate = 0m },
            new() { DateOperator = DateOperator.UntilDate, DateValue = "unreadable", Rate = 0.05m },
        ];
        var position = Position(2m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var valuation = new PooledBondValuation(_context, _anchor.AddDays(4));

        Assert.True(valuation.TryValueOn(position, _anchor.AddDays(1), out var value));
        Assert.Equal(200m, value);
        Assert.False(valuation.TryValueOn(position, _anchor.AddDays(3), out _));
    }

    [Fact]
    public async Task ValueOn_IsTheUnitValueOnTheAnchorDay_AndZeroBeforeIt()
    {
        var position = Position(2m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var valuation = new PooledBondValuation(_context, _anchor);

        Assert.Equal(200m, valuation.ValueOn(position, _anchor));
        Assert.Equal(0m, valuation.ValueOn(position, _anchor.AddDays(-1)));
    }

    [Fact]
    public async Task TryValueOn_ReturnsTheValueOfAnActivePosition_AndZeroForAnEmptyOne()
    {
        var position = Position(2m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var valuation = new PooledBondValuation(_context, _anchor);

        Assert.True(valuation.TryValueOn(position, _anchor, out var value));
        Assert.Equal(200m, value);
        Assert.True(valuation.TryValueOn(Position(0m, _anchor), _anchor, out var empty));
        Assert.Equal(0m, empty);
    }

    [Fact]
    public void TryValueOn_IsFalseInsteadOfThrowingWhenTheBondDefinitionIsMissing()
    {
        var valuation = new PooledBondValuation(_context, _anchor);

        Assert.False(valuation.TryValueOn(Position(1m, _anchor, bondId: 99), _anchor, out var value));
        Assert.Equal(0m, value);
    }

    [Theory]
    [InlineData(200)] // sold while accruing
    [InlineData(2600)] // redeemed after maturity
    public async Task ValueOn_ASaleAfterThePurchaseKeepsTheAccrualOfTheUnitsLeft(int saleOffset)
    {
        var sale = _anchor.AddDays(saleOffset);
        var held = Position(2m, _anchor);
        var kept = new OwnerLedgerPosition(1, 1m, sale.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc), held.LastIncreaseDate);
        await PooledBondValuation.LoadDetailsAsync(_context, [held], TestContext.Current.CancellationToken);
        var date = sale.AddDays(10);

        var value = new PooledBondValuation(_context, date).ValueOn(kept, date);

        Assert.Equal(BondEntry.GetPrice(_anchor, 1m, date, _details)[date], value);
        Assert.True(value > 100m);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(2600)]
    public async Task ValueOn_TopUpPreservesTheExistingLotBeforeAndAfterMaturity(int offset)
    {
        var late = _anchor.AddDays(offset);
        var original = Position(1m, _anchor);
        var posting = late.ToDateTime(new TimeOnly(10, 0), DateTimeKind.Utc);
        var walk = OwnerLedgerWalk.ForBonds(new([original], [new(1, 1, posting, 0.01m)]));
        var pooled = Assert.Single(walk.At(posting));
        await PooledBondValuation.LoadDetailsAsync(_context, [original, pooled], TestContext.Current.CancellationToken);
        var valuation = new PooledBondValuation(_context, late.AddDays(10));
        foreach (var date in new[] { late, late.AddDays(10) })
        {
            var oldLot = BondEntry.GetPrice(_anchor, 1m, date, _details)[date];
            var newLot = BondEntry.GetPrice(late, 0.01m, date, _details)[date];
            Assert.True(oldLot > 100m);
            Assert.Equal(oldLot + newLot, valuation.ValueOn(pooled, date));
            Assert.Equal(oldLot, valuation.ValueOn(original, date));
        }
    }

    [Fact]
    public async Task ValueOn_PreservesOpeningLotsAndPartialSaleAcrossRatePeriods()
    {
        _details.CalculationMethods.Insert(0,
            new BondCalculationMethod { Id = -1, DateOperator = DateOperator.UntilDate, DateValue = "2024-02-01", Rate = 0.02m });
        var topUp = _anchor.AddDays(10);
        var sale = _anchor.AddDays(25).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
        var walk = OwnerLedgerWalk.ForBonds(new([Position(3m, _anchor)],
            [new(1, 1, topUp.ToDateTime(TimeOnly.MinValue), 2m), new(1, 2, sale, -1.5m)]));
        var remaining = Assert.Single(walk.At(sale));
        await PooledBondValuation.LoadDetailsAsync(_context, walk, TestContext.Current.CancellationToken);

        var saleDay = DateOnly.FromDateTime(sale);
        var through = saleDay.AddDays(15);
        var valuation = new PooledBondValuation(_context, through);
        var historicalContext = new BondDashboardContext(MockRepository());
        await PooledBondValuation.LoadDetailsAsync(historicalContext, walk, TestContext.Current.CancellationToken);
        var historical = new PooledBondValuation(historicalContext, through);

        foreach (var date in new[] { saleDay, through, through.AddDays(15), through.AddDays(1) })
        {
            var expected = BondEntry.GetPrice(_anchor, 1.5m, date, _details)[date]
                + BondEntry.GetPrice(topUp, 2m, date, _details)[date];

            Assert.True(valuation.TryValueOnDay(remaining, date, out var oneDay));
            Assert.Equal(expected, oneDay);

            Assert.Equal(expected, historical.ValueOn(remaining, date));
            Assert.Equal(expected, valuation.ValueOn(remaining, date));
        }
    }

    private IBondDetailsRepository MockRepository()
    {
        var repository = new Mock<IBondDetailsRepository>();
        repository.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<int> ids, CancellationToken _) => ids.Contains(1) ? [_details] : []);
        return repository.Object;
    }

    [Fact]
    public async Task ValueOn_ZeroUnitsNeverNeedsADefinition()
    {
        var valuation = new PooledBondValuation(_context, _anchor);

        Assert.Equal(0m, valuation.ValueOn(Position(0m, _anchor, bondId: 99), _anchor));
        await PooledBondValuation.LoadDetailsAsync(_context, [Position(0m, _anchor, bondId: 99)], TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => _context.GetDetails(99));
    }

    [Fact]
    public async Task ValueOn_ThrowsTheExistingErrorsForAnActivePositionWithoutDefinitionOrMethods()
    {
        var missing = Position(1m, _anchor, bondId: 99);
        await PooledBondValuation.LoadDetailsAsync(_context, [missing], TestContext.Current.CancellationToken);
        var error = Assert.Throws<InvalidOperationException>(() => new PooledBondValuation(_context, _anchor).ValueOn(missing, _anchor));
        Assert.Equal("Bond valuation requires details for bond id 99.", error.Message);

        _details.CalculationMethods.Clear();
        var noMethods = Position(1m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [noMethods], TestContext.Current.CancellationToken);
        var methods = Assert.Throws<InvalidOperationException>(() => new PooledBondValuation(_context, _anchor).ValueOn(noMethods, _anchor));
        Assert.Equal("CalculationMethods can't be empty", methods.Message);
    }

    [Fact]
    public async Task ValueOn_LongHeldBond_PreparesOneHistoryForTheWholeRange()
    {
        var anchor = _anchor.AddDays(-3650);
        var position = Position(1m, anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var end = _anchor.AddDays(30);
        var valuation = new PooledBondValuation(_context, end);
        var expected = BondEntry.GetPrice(anchor, 1m, end, _details);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var date = _anchor; date <= end; date = date.AddDays(1))
            Assert.Equal(expected[date], valuation.ValueOn(position, date));
        var rangeBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        var beforeHistory = GC.GetAllocatedBytesForCurrentThread();
        BondEntry.GetPrice(anchor, 1m, end, _details);
        var historyBytes = GC.GetAllocatedBytesForCurrentThread() - beforeHistory;
        Assert.True(rangeBytes < historyBytes * 4 + 100_000, $"Range allocated {rangeBytes} bytes versus {historyBytes} for one history.");
    }

    [Fact]
    public async Task ValueOn_KeepsTheLastAccruedValueAfterMaturity_ThroughBothLookupPaths()
    {
        var position = Position(2m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var maturity = new DateOnly(2030, 1, 1);
        var matured = maturity.AddDays(400);
        var atMaturity = BondEntry.GetPrice(_anchor, 2m, maturity, _details)[maturity];

        Assert.Equal(atMaturity, new PooledBondValuation(_context, matured).ValueOn(position, matured));
        Assert.Equal(atMaturity, _context.GetOrComputePrice(1, _anchor, 2m, matured.AddDays(1)));
    }

    [Fact]
    public async Task ValueOn_CachedLotsDoNotAllocatePerLot()
    {
        const int lotCount = 100;
        LedgerPurchase? purchases = null;
        for (var i = 0; i < lotCount; i++)
            purchases = new LedgerPurchase(_anchor, 1m, purchases);

        var single = Position(1m, _anchor);
        var many = Position(lotCount, _anchor) with { Purchases = purchases };
        await PooledBondValuation.LoadDetailsAsync(_context, [single], TestContext.Current.CancellationToken);
        var valuation = new PooledBondValuation(_context, _anchor);
        Assert.Equal(100m, valuation.ValueOn(single, _anchor));
        Assert.Equal(lotCount * 100m, valuation.ValueOn(many, _anchor));

        var singleBytes = AllocatedBytes(single);
        var manyBytes = AllocatedBytes(many);

        Assert.True(manyBytes <= singleBytes + 256, $"One lot allocated {singleBytes} bytes and {lotCount} lots allocated {manyBytes} bytes.");

        long AllocatedBytes(OwnerLedgerPosition position)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            valuation.ValueOn(position, _anchor);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public async Task ValueOn_SharesMemoizedPricesWithTheRequestContext()
    {
        var position = Position(2m, _anchor);
        await PooledBondValuation.LoadDetailsAsync(_context, [position], TestContext.Current.CancellationToken);
        var date = _anchor.AddDays(5);

        var first = new PooledBondValuation(_context, date).ValueOn(position, date);
        var second = new PooledBondValuation(_context, date).ValueOn(position, date);

        Assert.Equal(first, second);
        Assert.Equal(first, _context.GetOrComputePrice(1, _anchor, 2m, date, () => throw new InvalidOperationException("Should be memoized")));
    }

    [Fact]
    public async Task LoadDetailsAsync_LoadsEveryPartitionOfAWalkedRangeOnce()
    {
        var requested = new List<int[]>();
        var repository = new Mock<IBondDetailsRepository>();
        repository.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyCollection<int> ids, CancellationToken _) => requested.Add([.. ids.Order()]))
            .ReturnsAsync([_details]);
        var context = new BondDashboardContext(repository.Object);
        var walk = OwnerLedgerWalk.ForBonds(new([new(1, 5m, _anchor.ToDateTime(TimeOnly.MinValue), _anchor.ToDateTime(TimeOnly.MinValue))], [new(2, 9, _anchor.ToDateTime(TimeOnly.MinValue), 1m)]));

        await PooledBondValuation.LoadDetailsAsync(context, walk, TestContext.Current.CancellationToken);
        await PooledBondValuation.LoadDetailsAsync(context, walk, TestContext.Current.CancellationToken);

        Assert.Equal([[1, 2]], requested);
    }

    private static BondDetails CreateDetails(int id, decimal unitValue, decimal rate) =>
        new(
            $"Bond {id}",
            "Issuer",
            new DateOnly(2023, 1, 1),
            new DateOnly(2030, 1, 1),
            [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = "2030-01-01", Rate = rate }],
            DefaultCurrency.PLN,
            BondType.InflationBond,
            unitValue)
        {
            Id = id,
        };
}