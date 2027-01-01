using FinanceManager.Components.Features.Dashboard.Models;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class InvestmentRateCardModelTests
{
    [Fact]
    public void MonthsWithoutSalary_HaveNoRateAndStayOutOfTheAverage()
    {
        var model = Create(new(2025, 8, 1), (6, 1000, 250), (7, 0, 900), (8, -50, 100), (9, 3000, 0), (10, 1000, -150));

        Assert.Equal(0.25m, model.Rate(6));
        Assert.Null(model.Rate(7));
        Assert.Null(model.Rate(8));
        Assert.Equal(0m, model.Rate(9));
        Assert.Equal(-0.15m, model.Rate(10));
        Assert.Equal(0.02m, model.Average);
    }

    [Fact]
    public void NoSalaryAtAll_HasNoAverage()
    {
        var model = Create(new(2025, 8, 1), (11, 0, 500));

        Assert.False(model.HasSalary);
        Assert.Null(model.Average);
    }

    [Theory]
    [InlineData(2025, 8, 1200)] // Ends in July: 100 before this year does not count, 700 in seven months does.
    [InlineData(2026, 2, 8400)] // Ends in January: only the last month counts.
    public void YearEndProjection_UsesOnlyMonthsOfTheCurrentYear(int year, int firstMonth, decimal expected)
    {
        var model = Create(new(year, firstMonth, 1), (0, 0, 100), (11, 0, 700));

        Assert.Equal(expected, model.YearEndProjection);
    }

    private static InvestmentRateCardModel Create(DateOnly first, params (int Index, decimal Salary, decimal Invested)[] months)
    {
        var salaries = new decimal[12];
        var invested = new decimal[12];
        foreach (var (index, salary, amount) in months) (salaries[index], invested[index]) = (salary, amount);
        return new(first, salaries, invested, []);
    }
}