using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.Dashboard.Models;

[Trait("Category", "Unit")]
public class InvestmentEarningsCardModelTests
{
    private static readonly DateTime _start = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FromResults_SortsBestFirst_AndTheRoundedRowsAddUpToTheTotal()
    {
        // Unrounded, the three effects of 0.004 make 0.01, which the rows would not show.
        var model = Create(
            new(1, false, "Loser", 10.004m, -5.004m, -1m, 0.004m),
            new(1, true, "Winner", -3.004m, 7.004m, 0m, 0.004m),
            new(2, false, "Flat", 0m, 0.004m, 0m, 0m));

        Assert.Equal(["Winner", "Flat", "Loser"], model.Rows.Select(row => row.Name));
        Assert.Equal([7m, 0m, -6m], model.Rows.Select(row => row.Earned));
        Assert.Equal(new("all", "All investments", 2m, 0m, -1m, 7m), model.Total);
        Assert.Equal(1m, model.Total.Earned);
        Assert.Equal(3, model.Rows.Select(row => row.Key).Distinct().Count());
        Assert.Equal(31, model.Days);
    }

    [Theory]
    [InlineData(179, false)]
    [InlineData(180, true)]
    public void ShowsYearlyReturn_OnlyForMoreThan180Days(int daysAfterStart, bool expected) =>
        Assert.Equal(expected, InvestmentEarningsCardModel.ShowsYearlyReturn(_start, _start.AddDays(daysAfterStart).AddHours(9)));

    private static InvestmentEarningsCardModel Create(params List<PortfolioReturnAttributionRow> rows) =>
        InvestmentEarningsCardModel.FromResults(
            PortfolioReturnAttributionResult.Available(rows, _start, _start.AddDays(30)),
            new(0.01m, TimeWeightedReturnStatus.Available, _start, _start.AddDays(30)),
            null);
}