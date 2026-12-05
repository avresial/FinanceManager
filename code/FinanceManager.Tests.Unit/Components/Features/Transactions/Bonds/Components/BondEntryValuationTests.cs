using FinanceManager.Components.Features.Transactions.Bonds.Components.TransactionHistory;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Bonds.Components;

[Trait("Category", "Unit")]
public class BondEntryValuationTests
{
    private static readonly DateTime _postingDate = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly _postingDay = DateOnly.FromDateTime(_postingDate);

    [Fact]
    public void TryCompute_ValuesTheBoughtUnitsAtPostingAndToday_WithTheBondAccrualModel()
    {
        var details = CreateDetails();
        var entry = new BondEntry(7, _postingDate, 2m, details.Id);
        var today = _postingDay.AddDays(10);

        var valuation = BondEntryValuation.TryCompute(entry, details, today);

        // 2 units of 100 PLN accrue round(2 * 3.65% / 365, 5) = 0.0002 units a day: 2.002 units after 10 days.
        Assert.NotNull(valuation);
        Assert.Equal(BondEntry.GetPrice(_postingDay, 2m, today, details)[today], valuation.ValueNow);
        Assert.Equal(200m, valuation.ValueAtPosting);
        Assert.Equal(200.2m, valuation.ValueNow);
        Assert.Equal(100m, valuation.UnitPriceAtPosting);
        Assert.Equal(100.1m, valuation.UnitPriceNow);
        Assert.Equal(new GainLoss(200m, 200.2m), valuation.GainLoss);
        Assert.Equal(0.2m, valuation.GainLoss.Amount);
        Assert.Equal(0.1m, valuation.GainLoss.Percent);
        Assert.Equal("PLN", valuation.Currency);
    }

    [Fact]
    public void TryCompute_OnThePostingDay_HasNoGainOrLoss()
    {
        var details = CreateDetails();

        var valuation = BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 2m, details.Id), details, _postingDay);

        Assert.NotNull(valuation);
        Assert.Equal(valuation.ValueAtPosting, valuation.ValueNow);
        Assert.Equal(0m, valuation.GainLoss.Amount);
        Assert.Equal(0m, valuation.GainLoss.Percent);
    }

    [Fact]
    public void TryCompute_UsesTheBondCurrency()
    {
        var details = CreateDetails(currency: DefaultCurrency.USD);

        var valuation = BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 1m, details.Id), details, _postingDay.AddDays(1));

        Assert.Equal("USD", valuation?.Currency);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(0)]
    public void TryCompute_ReturnsNull_ForSalesAndZeroUnits(int units)
    {
        var details = CreateDetails();

        Assert.Null(BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, units, details.Id), details, _postingDay.AddDays(10)));
    }

    [Fact]
    public void TryCompute_ReturnsNull_WithoutBondDetails() =>
        Assert.Null(BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 2m, 1), null, _postingDay.AddDays(10)));

    [Fact]
    public void TryCompute_ReturnsNull_WithoutCalculationMethods()
    {
        var details = new BondDetails("Test Bond", "Issuer", _postingDay, _postingDay.AddYears(1), []);

        Assert.Null(BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 2m, details.Id), details, _postingDay.AddDays(10)));
    }

    [Fact]
    public void TryCompute_ReturnsNull_ForAFuturePosting()
    {
        var details = CreateDetails();

        Assert.Null(BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 2m, details.Id), details, _postingDay.AddDays(-1)));
    }

    [Fact]
    public void TryCompute_ReturnsNull_WhenNoCalculationMethodCoversToday()
    {
        // The accrual model leaves days no method covers unpriced, so today has no value to compare with.
        var details = CreateDetails(rateUntil: _postingDay.AddDays(5));

        Assert.Null(BondEntryValuation.TryCompute(new BondEntry(7, _postingDate, 2m, details.Id), details, _postingDay.AddDays(10)));
    }

    private static BondDetails CreateDetails(Currency? currency = null, DateOnly? rateUntil = null)
    {
        var method = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = DateOperator.UntilDate,
            DateValue = (rateUntil ?? _postingDay.AddYears(2)).ToString("yyyy-MM-dd"),
            Rate = 0.0365m,
        };

        return new BondDetails("Test Bond", "Issuer", _postingDay, _postingDay.AddYears(2), [method], currency, unitValue: 100m) { Id = 1 };
    }
}