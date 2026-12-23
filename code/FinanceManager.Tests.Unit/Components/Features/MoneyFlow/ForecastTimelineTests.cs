using FinanceManager.Components.Features.MoneyFlow.Models;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Tests.Unit.Components.Features.MoneyFlow;

[Trait("Category", "Unit")]
public class ForecastTimelineTests
{
    private static readonly DateOnly _start = new(2026, 12, 23);

    [Fact]
    public void Answer_NamesTheLowestDaysAndTheIncomeThatEndsThem()
    {
        var timeline = Create(1373m, 90, Monthly("Internet", -67m, 28), Monthly("Salary", 5000m, 1), Monthly("Rent", -1000m, 4));

        Assert.Equal(new ForecastAnswer("Stays above zero until 23 Mar.", "Lowest 1,306.00 on 28–31 Dec, before Salary on 1 Jan.", false), timeline.Answer);
        Assert.Equal(5, timeline.Lowest.First.Offset);
        Assert.Equal(8, timeline.Lowest.Last.Offset);
        Assert.Empty(timeline.BelowZero);
    }

    [Fact]
    public void Answer_WithoutIncomeAfterTheLow_LeavesTheIncomeOut()
    {
        var timeline = Create(5000m, 30, Monthly("Rent", -1000m, 4));

        Assert.Equal("Lowest 4,000.00 on 4–22 Jan.", timeline.Answer?.Detail);
    }

    [Fact]
    public void Answer_WithSeveralIncomesOnTheDayAfterTheLow_NamesTheLargest()
    {
        var timeline = Create(100m, 30, Monthly("Refund", 20m, 1), Monthly("Salary", 5000m, 1), Monthly("Bonus", 9000m, 2));

        Assert.Equal("Lowest 100.00 on 23–31 Dec, before Salary on 1 Jan.", timeline.Answer?.Detail);
        Assert.Equal(["Refund", "Salary"], timeline.Days[9].Payments.Select(payment => payment.Name));
    }

    [Fact]
    public void Answer_WhenTheLowestBalanceIsTodayOnly_SaysToday()
    {
        var timeline = Create(100m, 30, Monthly("Salary", 5000m, 24));

        Assert.Equal("Lowest 100.00 today, before Salary on 24 Dec.", timeline.Answer?.Detail);
    }

    [Fact]
    public void Answer_BelowZeroOnce_GivesDatesAcrossNewYear()
    {
        var timeline = Create(1373m, 90, Monthly("Annual", -1533m, 30, RecurringCadence.Annual), Monthly("Internet", -67m, 28), Monthly("Salary", 5000m, 2));

        Assert.Equal(new ForecastAnswer("Below zero 30 Dec–1 Jan.", "Lowest -227.00, before Salary on 2 Jan.", true), timeline.Answer);
        var period = Assert.Single(timeline.BelowZero);
        Assert.Equal((7, 9), (period.First.Offset, period.Last.Offset));
    }

    [Theory]
    [InlineData("twice", "Below zero 24–25 Dec and on 27 Dec.")]
    [InlineData("often", "Below zero 3 times, first on 24 Dec.")]
    [InlineData("untilEnd", "Below zero from 25 Dec.")]
    [InlineData("fromStart", "Below zero until 24 Dec.")]
    [InlineData("always", "Stays below zero until 22 Jan.")]
    public void Answer_BelowZero_SaysWhen(string kind, string headline)
    {
        decimal[] balances = kind switch
        {
            "twice" => [1m, -1m, -2m, 1m, -1m, 1m],
            "often" => [1m, -1m, 1m, -1m, 1m, -5m, 1m],
            "untilEnd" => [1m, 1m, -1m],
            "fromStart" => [-1m, -1m, 1m],
            _ => [-1m]
        };

        var answer = FromBalances(balances).Answer;

        Assert.Equal(headline, answer?.Headline);
        Assert.True(answer?.IsBelowZero);
    }

    [Fact]
    public void Answer_WhenTheLowIsNotTheWholePeriodBelowZero_GivesItsDates() =>
        Assert.Equal("Lowest -2.00 on 25 Dec.", FromBalances(1m, -1m, -2m, 1m).Answer?.Detail);

    [Fact]
    public void Answer_ExactlyZero_IsNotBelowZero()
    {
        var timeline = Create(1000m, 60, Monthly("Rent", -1000m, 30), Monthly("Salary", 5000m, 2));

        Assert.Equal(new ForecastAnswer("Reaches zero on 30 Dec–1 Jan, before Salary on 2 Jan.", string.Empty, false), timeline.Answer);
        Assert.Empty(timeline.BelowZero);
    }

    [Fact]
    public void Months_CloseWithTheBalanceOfTheSeries()
    {
        var timeline = Create(1000m, 60, Monthly("Salary", 500m, 1), Monthly("Rent", -100m, 31));

        Assert.Equal(["31 Dec: 900.00", "31 Jan: 1300.00", "21 Feb: 1800.00"],
            timeline.Months.Select(month => FormattableString.Invariant($"{month.Last.Date.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}: {month.Last.Balance:F2}")));
        Assert.Equal([8, 31, 21], timeline.Months.Select(month => month.DayCount));
        Assert.Equal([1, 2, 1], timeline.Months.Select(month => month.Payments.Count));
    }

    [Theory]
    [InlineData(29, 2)]
    [InlineData(30, 1)]
    [InlineData(31, 28)]
    public void Months_StartTomorrow_AtTheEndOfAMonth(int day, int firstMonthDays)
    {
        var timeline = Create(new DateOnly(2027, 1, day), 100m, 60, Monthly("Late", -10m, 31));

        Assert.Equal(1, timeline.Months[0].First.Offset);
        Assert.Equal(firstMonthDays, timeline.Months[0].DayCount);
        Assert.Equal(60, timeline.Months.Sum(month => month.DayCount));
        Assert.Equal(day == 31 ? 28 : 31, Assert.Single(timeline.Rows).Day);
    }

    [Fact]
    public void Rows_AreOnePerPattern_WeeklyFirstThenByTheirFirstDay()
    {
        var timeline = Create(9000m, 90, Monthly("Gym", -129m, 11), Monthly("Gym", -129m, 10), Weekly("Market", -59m),
            Monthly("Rent", -1000m, 4), Monthly("Utilities", -100m, 4), Monthly("Water", -148m, 15, RecurringCadence.Quarterly));

        Assert.Equal([(null, "Market", "Fridays"), (4, "Rent", null), (null, "Utilities", null), (10, "Gym", null), (11, "Gym", null), (15, "Water", "Quarterly")],
            timeline.Rows.Select(row => (row.Day, row.Name, row.Note)));
        Assert.Equal(6, timeline.Rows.Select(row => row.PatternId).Distinct().Count());
        Assert.Equal([2, 9, 16], timeline.Rows[0].Payments.Take(3).Select(payment => payment.Offset));
        Assert.Equal(-59m, timeline.Rows[0].Amount);
        Assert.Equal(3, timeline.Rows[1].Payments.Count);
    }

    [Fact]
    public void Payments_RepeatOnlyTheAmountOfTheirOwnPattern()
    {
        var pattern = Monthly("Video", -25m, 12);
        pattern[2].Amount = pattern[3].Amount = -31m;

        var timeline = Create(1000m, 90, pattern, Monthly("Video", -25m, 13));

        Assert.Equal([false, true, true], timeline.Rows[1].Payments.Select(payment => payment.IsRepeat));
        Assert.Equal([false, false, true], timeline.Rows[0].Payments.Select(payment => payment.IsRepeat));
    }

    [Fact]
    public void Days_HoldTheBalanceOfTheSeriesAndTheirPaymentsWithIncomeFirst()
    {
        var forecast = Forecast(_start, 100m, 30, Monthly("A bill", -10m, 1), Monthly("Salary", 500m, 1));

        var timeline = ForecastTimeline.Create(forecast, _start);

        Assert.Equal(forecast.ForecastSeries.Select(point => point.Value), timeline.Days.Select(day => day.Balance));
        Assert.Equal(["Salary", "A bill"], timeline.Days[9].Payments.Select(payment => payment.Name));
        Assert.Equal(9, timeline.PaymentDayAfter(0)?.Offset);
        Assert.Null(timeline.PaymentDayAfter(9));
        Assert.Equal(9, timeline.PaymentDayBefore(30)?.Offset);
        Assert.Null(timeline.PaymentDayBefore(9));
    }

    [Fact]
    public void Days_WithoutAPoint_KeepTheBalanceBefore()
    {
        var forecast = Forecast(_start, 100m, 30);
        forecast.ForecastSeries = [new(At(_start), 100m), new(At(_start.AddDays(3)), 40m)];

        var timeline = ForecastTimeline.Create(forecast, _start);

        Assert.Equal([100m, 100m, 100m, 40m, 40m], timeline.Days.Take(5).Select(day => day.Balance));
        Assert.Equal(31, timeline.Days.Count);
    }

    [Fact]
    public void WithoutPayments_ThereIsNoAnswerAndNoRow()
    {
        var timeline = Create(100m, 30);

        Assert.Null(timeline.Answer);
        Assert.Empty(timeline.Rows);
        Assert.Equal(100m, timeline.Start.Balance);
        Assert.Equal(2, timeline.Months.Count);
        Assert.Empty(ForecastPlot.Create(timeline, ForecastPlotLayout.Wide).Labels);
    }

    [Fact]
    public void ForecastOfAnEarlierDay_DoesNotCallItsFirstDayToday()
    {
        var timeline = ForecastTimeline.Create(Forecast(_start, 100m, 30, Monthly("Salary", 10m, 24)), _start.AddDays(2));

        Assert.False(timeline.StartsToday);
        Assert.Equal("23 Dec", timeline.StartName);
        Assert.Equal("Lowest 100.00 on 23 Dec, before Salary on 24 Dec.", timeline.Answer?.Detail);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Plot_DrawsShortHistories(int points)
    {
        var forecast = Forecast(_start, 100m, 30, Monthly("Salary", 10m, 24));
        forecast.HistoricalSeries = [.. Enumerable.Range(0, points).Select(day => new TimeSeriesModel(At(_start.AddDays(-day)), 80m))];

        var plot = ForecastPlot.Create(ForecastTimeline.Create(forecast, _start), ForecastPlotLayout.Wide);

        Assert.Equal(Math.Max(1, points), plot.PastDays);
        Assert.StartsWith($"M-{Math.Max(1, points)} ", plot.PastLine);
        Assert.DoesNotContain("NaN", plot.PastLine);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-50)]
    public void Plot_OfNothingButZeroOrLess_StaysInside(int balance)
    {
        var forecast = Forecast(_start, balance, 30, Weekly("Free", 0m));
        forecast.HistoricalSeries = [];
        var plot = ForecastPlot.Create(ForecastTimeline.Create(forecast, _start), ForecastPlotLayout.Wide);

        Assert.InRange(plot.Zero, 0, 100);
        Assert.InRange(plot.Y(balance), 0, 100);
        Assert.Equal(balance < 0, plot.HasBelowZero);
    }

    [Fact]
    public void Plot_OfAPastBelowZero_ShowsAllOfItWithoutAWarning()
    {
        var forecast = Forecast(_start, 100m, 90, Monthly("Refund", 20m, 24));
        forecast.HistoricalSeries = [new(At(_start.AddDays(-30)), -300m), new(At(_start.AddDays(-29)), 50m), new(At(_start.AddDays(-1)), -200m)];
        var timeline = ForecastTimeline.Create(forecast, _start);

        foreach (var (layout, lowest) in new[] { (ForecastPlotLayout.Wide, -300m), (ForecastPlotLayout.Narrow, -200m) })
        {
            var plot = ForecastPlot.Create(timeline, layout);
            Assert.InRange(plot.Y(lowest), 0, 100);
            Assert.True(plot.HasZeroLine);
            Assert.False(plot.HasBelowZero);
        }

        Assert.Equal("Stays above zero until 23 Mar.", timeline.Answer?.Headline);
        Assert.False(timeline.Answer?.IsBelowZero);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutABalanceForTheFirstDay_ThereIsNoTimeline(bool hasLaterPoint)
    {
        var forecast = Forecast(_start, 100m, 30, Monthly("Salary", 10m, 24));
        forecast.ForecastSeries = hasLaterPoint ? [new(At(_start.AddDays(3)), 40m)] : [];

        Assert.False(ForecastTimeline.CanCreate(forecast));
        Assert.Throws<ArgumentException>(() => ForecastTimeline.Create(forecast, _start));
    }

    [Fact]
    public void Plot_WritesTodayTheLowestAndTheMonthEnds()
    {
        var plot = ForecastPlot.Create(
            Create(1373m, 90, Monthly("Internet", -67m, 28), Monthly("Salary", 5000m, 1), Monthly("Rent", -2000m, 4)), ForecastPlotLayout.Wide);

        Assert.Equal(["Today", "Lowest 1,306.00", "4,239.00", "7,172.00", "10,172.00"], plot.Labels.Select(label => label.Text));
        Assert.Empty(ForecastPlot.Create(Create(1373m, 90, Monthly("Rent", -20m, 4)), ForecastPlotLayout.Narrow).Labels);
    }

    [Fact]
    public void Plot_BelowZero_WritesTheDatesInRed()
    {
        var plot = ForecastPlot.Create(Create(1373m, 90, Monthly("Rent", -2000m, 4)), ForecastPlotLayout.Wide);

        Assert.Contains(plot.Labels, label => label is { Text: "Below zero from 4 Jan", IsNegative: true });
        Assert.Equal(12, plot.Marked.Offset);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(90)]
    public void Plot_LabelsNeverTouchEachOtherOrTheLine(int horizon)
    {
        var layout = ForecastPlotLayout.Wide;
        var dayWidth = layout.DayWidth(horizon);
        for (var shift = 0; shift < 40; shift++)
        {
            foreach (var salaryDay in new[] { 1, 10, 27 })
            {
                foreach (var rent in new[] { -900m, -2500m, -5200m })
                {
                    var timeline = Create(_start.AddDays(shift), 1373m, horizon, Monthly("Salary", 5000m, salaryDay), Monthly("Rent", rent, 4), Weekly("Market", -59m), Monthly("Bill", -700m, 20));
                    var plot = ForecastPlot.Create(timeline, layout);
                    var boxes = plot.Labels.Select(label =>
                    {
                        var width = label.Text.Length * 7.2;
                        var left = label.EndsAtEdge ? label.Edge * dayWidth - label.Gap - width : label.Edge * dayWidth + label.Gap;
                        var top = label.Top * layout.Height / 100 + label.Shift;
                        return (label.Text, Left: left, Right: left + width, Top: top, Bottom: top + 16);
                    }).ToList();

                    for (var i = 0; i < boxes.Count; i++)
                    {
                        var box = boxes[i];
                        Assert.DoesNotContain(boxes.Skip(i + 1), other => box.Left < other.Right && other.Left < box.Right && box.Top < other.Bottom && other.Top < box.Bottom);
                        var under = timeline.History.Append(timeline.Start).Concat(timeline.Days)
                            .Where(day => (day.Offset - 1) * dayWidth < box.Right && day.Offset * dayWidth > box.Left)
                            .Select(day => plot.Y(day.Balance) * layout.Height / 100).ToList();
                        Assert.True(under.Max() < box.Top || under.Min() > box.Bottom, $"{box.Text} touches the line ({horizon} days from {timeline.Start.Date}, {salaryDay}, {rent})");
                    }
                }
            }
        }
    }

    private static DateTime At(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private static ForecastTimeline Create(decimal balance, int horizon, params CashFlowForecastTransaction[][] patterns) => Create(_start, balance, horizon, patterns);

    private static ForecastTimeline Create(DateOnly start, decimal balance, int horizon, params CashFlowForecastTransaction[][] patterns) =>
        ForecastTimeline.Create(Forecast(start, balance, horizon, patterns), start);

    /// <summary>A forecast with one payment on 22 January and the given balances; the last one stays to the end.</summary>
    private static ForecastTimeline FromBalances(params decimal[] balances)
    {
        var forecast = Forecast(_start, 0m, 30, Monthly("Bill", -1m, 22));
        forecast.ForecastSeries = [.. balances.Select((balance, offset) => new TimeSeriesModel(At(_start.AddDays(offset)), balance))];
        return ForecastTimeline.Create(forecast, _start);
    }

    private static CashFlowForecast Forecast(DateOnly start, decimal balance, int horizon, params CashFlowForecastTransaction[][] patterns)
    {
        var end = At(start.AddDays(horizon));
        List<CashFlowForecastTransaction> expected = [.. patterns.SelectMany(pattern => pattern).Where(payment => payment.Date > At(start) && payment.Date <= end)];
        return new CashFlowForecast
        {
            Currency = "PLN",
            AsOfDate = At(start),
            HorizonDays = horizon,
            HasForecastableActivity = expected.Count > 0,
            HistoricalSeries = [.. Enumerable.Range(-30, 31).Select(day => new TimeSeriesModel(At(start.AddDays(day)), balance - day * 20m))],
            ForecastSeries = [.. Enumerable.Range(0, horizon + 1).Select(day => new TimeSeriesModel(At(start.AddDays(day)),
                balance + expected.Where(payment => payment.Date <= At(start.AddDays(day))).Sum(payment => payment.Amount)))],
            ExpectedTransactions = expected
        };
    }

    private static CashFlowForecastTransaction[] Monthly(string name, decimal amount, int day, RecurringCadence cadence = RecurringCadence.Monthly) =>
        Pattern(name, amount, cadence, Enumerable.Range(0, 7)
            .Where(month => cadence switch { RecurringCadence.Quarterly => (month + 11) % 3 == 0, RecurringCadence.Annual => month == 0, _ => true })
            .Select(month => new DateOnly(2026, 12, 1).AddMonths(month))
            .Select(month => new DateOnly(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)))));

    // Christmas Day 2026 is a Friday.
    private static CashFlowForecastTransaction[] Weekly(string name, decimal amount) =>
        Pattern(name, amount, RecurringCadence.Weekly, Enumerable.Range(0, 25).Select(week => new DateOnly(2026, 12, 25).AddDays(week * 7)));

    private static CashFlowForecastTransaction[] Pattern(string name, decimal amount, RecurringCadence cadence, IEnumerable<DateOnly> dates)
    {
        var id = Guid.NewGuid();
        return [.. dates.Select(date => new CashFlowForecastTransaction { PatternId = id, Description = name, Amount = amount, Cadence = cadence, Date = At(date) })];
    }
}