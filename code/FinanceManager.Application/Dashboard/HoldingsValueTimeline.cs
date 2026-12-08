using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Application.Dashboard;

/// <summary>Puts the value, capital and benchmark series of the holdings value hero on one daily timeline.</summary>
internal static class HoldingsValueTimeline
{
    /// <summary>
    /// Every date of any series becomes a point, and each series carries its latest value across dates it does not have, except
    /// that a day with no capital and no value or benchmark point is a closed position: value 0 and no benchmark.
    /// Capital and benchmark stay null before their first point. Leading days with neither value nor capital are trimmed, so the
    /// chart starts at the first holding, and the last point is carried to <paramref name="end"/>'s date.
    /// </summary>
    public static List<HoldingsValuePointDto> Build(IReadOnlyDictionary<DateTime, decimal> value,
        IReadOnlyDictionary<DateTime, decimal> capital, IReadOnlyDictionary<DateTime, decimal>? benchmark, DateTime end)
    {
        var values = ByDay(value);
        var capitals = ByDay(capital);
        var benchmarks = benchmark is null ? null : ByDay(benchmark);
        var days = values.Keys.Concat(capitals.Keys).Concat(benchmarks?.Keys ?? Enumerable.Empty<DateTime>()).Distinct().Order().ToList();

        List<HoldingsValuePointDto> points = [];
        decimal? lastValue = null, lastCapital = null, lastBenchmark = null;
        foreach (var day in days)
        {
            lastCapital = capitals.TryGetValue(day, out var c) ? c : lastCapital;
            // The value and benchmark services omit days worth nothing. With no capital left everything was sold, so such a
            // day is empty rather than a copy of the last held value.
            var closed = lastCapital == 0m;
            lastValue = values.TryGetValue(day, out var v) ? v : closed ? 0m : lastValue;
            if (benchmarks is not null)
                lastBenchmark = benchmarks.TryGetValue(day, out var b) ? b : closed ? null : lastBenchmark;

            if (points.Count == 0 && (lastValue ?? 0m) == 0m && (lastCapital ?? 0m) == 0m) continue;
            points.Add(new(day, lastValue ?? 0m, lastCapital, lastBenchmark));
        }

        if (points.Count > 0 && points[^1].Date < end.Date)
            points.Add(points[^1] with { Date = DateTime.SpecifyKind(end.Date, DateTimeKind.Utc) });
        return points;
    }

    private static Dictionary<DateTime, decimal> ByDay(IReadOnlyDictionary<DateTime, decimal> series) =>
        series.GroupBy(point => DateTime.SpecifyKind(point.Key.Date, DateTimeKind.Utc))
            .ToDictionary(group => group.Key, group => group.MaxBy(point => point.Key).Value);
}