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
            new Dictionary<DateTime, decimal> { [Day(2)] = 121m },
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
}