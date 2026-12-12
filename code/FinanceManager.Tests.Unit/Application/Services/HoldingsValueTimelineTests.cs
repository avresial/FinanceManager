using FinanceManager.Application.Dashboard;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public class HoldingsValueTimelineTests
{
    private static DateTime Day(int day) => new(2026, 11, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Build_AlignsSeriesOnEveryDateAndCarriesMissingValues()
    {
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 100m, [Day(3)] = 130m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 100m, [Day(2)] = 120m },
            new Dictionary<DateTime, decimal> { [Day(2)] = 121m, [Day(3)] = 121m },
            Day(3));

        Assert.Equal(
            [new HoldingsValuePointDto(Day(1), 100m, 100m, null), new(Day(2), 100m, 120m, 121m), new(Day(3), 130m, 120m, 121m)],
            points);
    }

    [Fact]
    public void Build_TrimsLeadingDaysWithoutValueOrCapital()
    {
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 0m, [Day(2)] = 0m, [Day(3)] = 50m, [Day(4)] = 0m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 0m, [Day(2)] = 40m, [Day(4)] = 0m },
            null,
            Day(4));

        // Day 2 has capital before the first quote, so the chart starts there; the later sale to zero is kept.
        Assert.Equal(
            [new HoldingsValuePointDto(Day(2), 0m, 40m, null), new(Day(3), 50m, 40m, null), new(Day(4), 0m, 0m, null)],
            points);
    }

    [Fact]
    public void Build_ExtendsTheLastPointToTheRangeEndDate()
    {
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 100m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 90m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 95m },
            Day(5).AddHours(13));

        Assert.Equal([new HoldingsValuePointDto(Day(1), 100m, 90m, 95m), new(Day(5), 100m, 90m, 95m)], points);
    }

    [Fact]
    public void Build_UsesTheLatestValueOfADayAndNoPointsForAnEmptyHistory()
    {
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 100m, [Day(1).AddHours(18)] = 110m },
            new Dictionary<DateTime, decimal>(),
            null,
            Day(1).AddHours(20));

        Assert.Equal([new HoldingsValuePointDto(Day(1), 110m, null, null)], points);
        Assert.Empty(HoldingsValueTimeline.Build(new Dictionary<DateTime, decimal> { [Day(1)] = 0m },
            new Dictionary<DateTime, decimal>(), null, Day(2)));
    }

    [Fact]
    public void Build_LeavesASoldOutGapEmptyWhereTheValueAndBenchmarkSeriesOmitTheDays()
    {
        // Sold everything after day 2 and bought again on day 15. Like the real services, value and benchmark omit days worth
        // nothing, while capital is daily.
        var capital = Enumerable.Range(1, 15).ToDictionary(Day, day => day is >= 3 and <= 14 ? 0m : 1_000m);
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 1_000m, [Day(2)] = 1_000m, [Day(15)] = 1_000m },
            capital,
            new Dictionary<DateTime, decimal> { [Day(1)] = 1_200m, [Day(2)] = 1_200m, [Day(15)] = 1_200m },
            Day(15));

        Assert.Equal(15, points.Count);
        Assert.All(points.Where(p => p.Date >= Day(3) && p.Date <= Day(14)), p => Assert.Equal((0m, 0m, (decimal?)null), (p.Value, p.Capital!.Value, p.Benchmark)));
        Assert.Equal(new HoldingsValuePointDto(Day(15), 1_000m, 1_000m, 1_200m), points[^1]);
    }

    [Fact]
    public void Build_DropsTheBenchmarkToZeroOnDaysItOmitsWhileStillHolding()
    {
        // Bought 10 at 100, then sold 5 at 200 against a flat benchmark: the withdrawal empties the shadow portfolio, so the
        // benchmark service omits the later days while the position and its capital stay open.
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 1_000m, [Day(2)] = 1_000m, [Day(3)] = 1_000m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 1_000m, [Day(2)] = 500m, [Day(3)] = 500m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 1_000m },
            Day(4));

        Assert.Equal([1_000m, 0m, 0m, 0m], points.Select(p => p.Benchmark));
    }

    [Fact]
    public void Build_KeepsAnExplicitValueOnADayWithoutCapital()
    {
        // A holding received at no cost still has a market value.
        var points = HoldingsValueTimeline.Build(
            new Dictionary<DateTime, decimal> { [Day(1)] = 30m, [Day(2)] = 31m },
            new Dictionary<DateTime, decimal> { [Day(1)] = 0m, [Day(2)] = 0m },
            null,
            Day(2));

        Assert.Equal([new HoldingsValuePointDto(Day(1), 30m, 0m, null), new(Day(2), 31m, 0m, null)], points);
    }
}