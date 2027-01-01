using FinanceManager.Components.Features.Transactions.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Components;

[Trait("Category", "Unit")]
public sealed class TransactionValueChartModelTests
{
    private static readonly DateTime _start = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly TransactionKindDto[] _all = [TransactionKindDto.Cash, TransactionKindDto.Bond, TransactionKindDto.Investment];

    [Fact]
    public void SeveralTypes_StackFromInvestmentsToCash_AndStripeTheDebtDownToTheTotal()
    {
        var model = Model(_all, new(_start, 300m, -200m, 100m, 600m), new(_start.AddDays(1), 300m, -200m, 100m, 600m));

        Assert.Equal(["Cash", "Cash owed", "Bonds", "Investments"], model.Parts.Select(part => part.Name));
        Assert.Equal(["var(--fm-value-investments)", "var(--fm-value-bonds)", "var(--fm-value-cash)"], model.Bands.Select(band => band.Color));
        // 0 to 1,000: the bands reach 600, 700 and 1,000, and the total 800.
        Assert.Equal(["M0 400H2V1000H0Z", "M0 300H2V400H0Z", "M0 0H2V300H0Z"], model.Bands.Select(band => band.Path));
        Assert.Equal("M0 200H2", model.TotalLine);
        Assert.Equal("polygon(0% 0%,100% 0%,100% 20%,0% 20%)", model.OwedClip);
        Assert.Null(model.ZeroPercent);
    }

    [Fact]
    public void UnknownValue_LeavesAGap_AndIsNeverDrawnAsZero()
    {
        var model = Model([TransactionKindDto.Bond], new(_start, 0m, 0m, 100m, 0m) { Capital = 90m },
            new(_start.AddDays(1), 0m, 0m, null, 0m), new(_start.AddDays(2), 0m, 0m, 100m, 0m) { Capital = 90m });

        Assert.Equal(2, model.TotalLine.Count(letter => letter == 'M'));
        Assert.StartsWith("M0 ", model.TotalLine);
        Assert.Contains("H1M2 ", model.TotalLine);
        Assert.Equal(2, Assert.Single(model.Bands).Path.Count(letter => letter == 'Z'));
        Assert.Equal(2, model.CapitalLine!.Count(letter => letter == 'M'));
        // The scale follows the known values, not a zero for the unknown one.
        Assert.DoesNotContain(model.Amounts, amount => amount.Text == "0");
    }

    [Fact]
    public void CashBelowZero_KeepsTheZeroLineInsideThePlot()
    {
        var model = Model([TransactionKindDto.Cash], new(_start, 100m, -400m, 0m, 0m), new(_start.AddDays(1), 600m, -400m, 0m, 0m));

        Assert.InRange(model.ZeroPercent!.Value, 1, 99);
        Assert.Contains(model.Amounts, amount => amount.Text == "0");
        Assert.Contains(model.Amounts, amount => amount.Text.StartsWith('-'));
        Assert.NotNull(model.OwedClip);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 2)]
    [InlineData(93, 7)]
    [InlineData(1827, 7)]
    public void Dates_AreAtMostSevenAndStayInsideThePlot(int days, int expected)
    {
        var model = Model(_all, [.. Enumerable.Range(0, days).Select(day => new TransactionDailyValuePointDto(_start.AddDays(day), 1m, 0m, 1m, 1m))]);

        Assert.Equal(expected, model.Dates.Count);
        Assert.All(model.Dates, date => Assert.InRange(date.Percent, 0, 100));
    }

    [Theory]
    [InlineData(18_000, new[] { "0", "5k", "10k", "15k", "20k" })]
    [InlineData(1_800, new[] { "0", "0.5k", "1.0k", "1.5k", "2.0k" })]
    [InlineData(45, new[] { "0", "10", "20", "30", "40", "50" })]
    public void Amounts_ReadLikeTheOtherCharts(int top, string[] expected) =>
        Assert.Equal(expected, Model(_all, new(_start, top / 3m, 0m, top / 3m, top / 3m), new(_start.AddDays(1), 0m, 0m, 1m, 1m)).Amounts.Select(amount => amount.Text));

    private static TransactionValueChartModel Model(TransactionKindDto[] kinds, params TransactionDailyValuePointDto[] points) =>
        new(new("PLN", [], [.. kinds], null, [.. points]), isMobile: false);
}