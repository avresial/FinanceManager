using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Valuation;

namespace FinanceManager.Tests.Unit.Domain.Entities.Bonds;

[Collection("Domain")]
[Trait("Category", "Unit")]
public class BondRateScheduleTests
{
    [Theory]
    [InlineData("2025-06-30", 1)]
    [InlineData("2025-12-31", 1)]
    [InlineData("2026-01-01", 2)]
    [InlineData("2026-12-31", 2)]
    [InlineData("2027-01-01", 3)]
    public void GetRate_UsesTheEarliestLastDayThatStillApplies_WhateverTheStoredOrder(string day, int percent)
    {
        BondRateSchedule schedule = new(Bond((1, "2027-12-31", 0.03m), (2, "2025-12-31", 0.01m), (3, "2026-12-31", 0.02m)));

        Assert.Equal(percent / 100m, schedule.GetRate(DateOnly.Parse(day))!.Rate);
    }

    [Fact]
    public void GetRate_AfterTheLastDay_IsNothing() =>
        Assert.Null(new BondRateSchedule(Bond((1, "2025-12-31", 0.01m))).GetRate(new(2026, 1, 1)));

    [Fact]
    public void GetRate_OfTwoWithTheSameLastDay_IsTheOneStoredFirst()
    {
        BondRateSchedule schedule = new(Bond((9, "2025-12-31", 0.09m), (4, "2025-12-31", 0.04m)));

        Assert.Equal(0.04m, schedule.GetRate(new(2025, 1, 1))!.Rate);
    }

    [Fact]
    public void GetRate_WithAnUnreadableDate_FailsOnlyWhenThatRateMightApply()
    {
        BondRateSchedule schedule = new(Bond((1, "soon", 0.09m), (2, "2025-12-31", 0.04m)));

        Assert.Equal(0.04m, schedule.GetRate(new(2025, 1, 1))!.Rate);
        Assert.Throws<FormatException>(() => schedule.GetRate(new(2026, 1, 1)));
    }

    [Fact]
    public void HasRates_IsFalse_WhenNoOperatorIsSupported()
    {
        var bond = Bond((1, "2025-12-31", 0.09m));
        bond.CalculationMethods[0].DateOperator = (DateOperator)99;

        BondRateSchedule schedule = new(bond);

        Assert.False(schedule.HasRates);
        Assert.Null(schedule.GetRate(new(2025, 1, 1)));
    }

    [Fact]
    public void GetPrice_AccruesTheSame_InEveryStoredOrder()
    {
        (int, string, decimal)[] rates = [(1, "2025-01-03", 0.0365m), (2, "2025-01-05", 0.073m), (3, "2025-01-09", 0.365m)];
        DateOnly start = new(2025, 1, 1), end = new(2025, 1, 8);

        var ordered = BondEntry.GetPrice(start, 1000m, end, Bond(rates));
        var reversed = BondEntry.GetPrice(start, 1000m, end, Bond([.. rates.Reverse()]));

        Assert.Equal(ordered, reversed);
        // Two days at 0.1, two at 0.2 and three at 1.
        Assert.Equal(1003.6m, ordered[end]);
    }

    private static BondDetails Bond(params (int Id, string LastDay, decimal Rate)[] rates) =>
        new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31),
            [.. rates.Select(rate => new BondCalculationMethod { Id = rate.Id, DateValue = rate.LastDay, Rate = rate.Rate })], unitValue: 1m);
}