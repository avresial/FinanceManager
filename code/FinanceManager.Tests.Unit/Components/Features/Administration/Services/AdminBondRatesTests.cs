using FinanceManager.Components.Features.Administration.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Services;

[Trait("Category", "Unit")]
public class AdminBondRatesTests
{
    private static readonly DateOnly _today = new(2026, 7, 15);

    [Theory]
    [InlineData("4,25", "4.25")]
    [InlineData("4.25", "4.25")]
    [InlineData("4,25%", "4.25")]
    [InlineData(" 4.25 % ", "4.25")]
    [InlineData("1.000,5", null)]
    [InlineData("four", null)]
    [InlineData("", null)]
    public void ParsePercent_ReadsPointAndComma(string text, string? expected) =>
        Assert.Equal(expected, AdminBondRates.ParsePercent(text) is decimal percent ? AdminBondRates.ToInput(percent) : null);

    [Fact]
    public void GetPeriods_OfOldData_SortsAndMarksWhatNeverApplies()
    {
        var periods = AdminBondRates.GetPeriods(Bond((1, "2028-02-28"), (2, "2027-02-28"), (3, "2027-02-28"), (4, "someday")));

        Assert.Equal([2, 3, 1, 4], periods.Select(period => period.Rate.Id));
        Assert.Equal([true, false, true, false], periods.Select(period => period.IsUsed));
        Assert.Equal(new DateOnly(2027, 3, 1), periods[2].Start);
    }

    [Fact]
    public void GetPeriods_OfTheLastPossibleDayTwice_MarksTheSecond() =>
        Assert.Equal([true, false], AdminBondRates.GetPeriods(Bond((1, "9999-12-31"), (2, "9999-12-31"))).Select(period => period.IsUsed));

    [Theory]
    [InlineData("2026-07-15", "2025-03-01", "5.00%", true)]
    [InlineData("2026-07-14", "2025-03-01", "Ended", false)]
    [InlineData("2027-07-14", "2026-07-16", "Upcoming", false)]
    [InlineData("someday", "2025-03-01", "No rate", false)]
    public void GetRateToday_IncludesTheLastDay(string lastDay, string start, string text, bool isRate)
    {
        var bond = Bond((1, lastDay));
        bond.StartEmissionDate = AdminBondRates.ParseDay(start)!.Value;
        Assert.Equal((text, isRate), AdminBondRates.GetRateToday(bond, _today));
    }

    [Theory]
    [InlineData("2027-02-28", "2028-02-29")]
    [InlineData("2028-02-28", "2029-02-28")]
    [InlineData("2028-02-29", "2029-02-28")]
    [InlineData("2026-07-14", "2027-07-14")]
    [InlineData("9999-12-31", "9999-12-31")]
    public void GetNextLastDay_IsAYearLater(string lastDay, string expected) =>
        Assert.Equal(expected, AdminBondRates.ToInput(AdminBondRates.GetNextLastDay(AdminBondRates.ParseDay(lastDay)!.Value)));

    [Theory]
    [InlineData("0.05", "0.05%, not 5%?")]
    [InlineData("0.5", null)]
    [InlineData("0", null)]
    [InlineData("4", null)]
    [InlineData("25", null)]
    [InlineData("25.01", "25.01% is unusually high.")]
    [InlineData("53000", "53,000.00% is unusually high.")]
    [InlineData("four", null)]
    public void GetHint_AsksAboutUnusualRates(string text, string? expected) => Assert.Equal(expected, AdminBondRates.GetHint(text));

    [Theory]
    [InlineData("0.053", "0.053% a year is unusually low.")]
    [InlineData("0.5", null)]
    [InlineData("5.3", null)]
    [InlineData("25", null)]
    [InlineData("530", "530.00% a year is unusually high.")]
    public void GetWarning_IsOnlyForUnusualRates(string text, string? expected) =>
        Assert.Equal(expected, AdminBondRates.GetWarning(AdminBondRates.ParsePercent(text)!.Value));

    private static BondDetails Bond(params (int Id, string LastDay)[] rates) =>
        new("Larch 38", "Alder Basin", new(2025, 3, 1), new(2025, 3, 31), [.. rates.Select(rate => new BondCalculationMethod { Id = rate.Id, DateValue = rate.LastDay, Rate = 0.05m })]);
}