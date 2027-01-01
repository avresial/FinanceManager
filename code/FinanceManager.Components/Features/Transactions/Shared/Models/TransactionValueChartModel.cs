using FinanceManager.Components.Features.Dashboard.Components.Cards;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Contracts.Dashboard;
using System.Globalization;
using System.Text;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>
/// The daily values as shapes. Every day is one step as wide as the others, in a plot of <see cref="Days"/> by <see cref="Height"/> units
/// that stretches to the room it gets. An unknown value leaves a gap and is never drawn as zero.
/// </summary>
public sealed class TransactionValueChartModel
{
    public const int Height = 1000;
    public const string CapitalColor = "var(--mud-palette-text-secondary)";
    public const string BenchmarkColor = CardChartColors.Benchmark;

    private static readonly TransactionValuePart _cash = new("Cash", TransactionKindDto.Cash, "var(--fm-value-cash)");
    private static readonly TransactionValuePart _owed = new("Cash owed", TransactionKindDto.Cash, "var(--fm-value-cash)", IsOwed: true);
    private static readonly TransactionValuePart _bonds = new("Bonds", TransactionKindDto.Bond, "var(--fm-value-bonds)");
    private static readonly TransactionValuePart _investments = new("Investments", TransactionKindDto.Investment, "var(--fm-value-investments)");

    private readonly double _min;
    private readonly double _max;

    public TransactionValueChartModel(TransactionDailyValuesDto values, bool isMobile)
    {
        Values = values;
        OnlyKind = values.Kinds is [var kind] ? kind : null;
        Parts = [.. new[] { _cash, _owed, _bonds, _investments }.Where(part => values.Kinds.Contains(part.Kind) && Points.Any(point => part.On(point) != 0m))];
        HasCapital = Points.Any(point => point.Capital is not null);
        HasBenchmark = Points.Any(point => point.Benchmark is not null);

        // Investments lie at the bottom, then bonds, then cash, so what moves most is on top.
        TransactionValuePart[] stack = [.. Parts.Where(part => !part.IsOwed).Reverse()];
        var tops = Points.Select(point => stack.Sum(part => part.On(point) ?? 0m)).ToList();
        StartsAtZero = OnlyKind is null or TransactionKindDto.Cash;
        List<decimal> drawn = [.. tops.Where((_, day) => StartsAtZero || Points[day].Total is not null), .. Points.Select(point => point.Total).OfType<decimal>(),
            .. Points.Select(point => point.Capital).OfType<decimal>(), .. Points.Select(point => point.Benchmark).OfType<decimal>(),
            .. StartsAtZero ? [0m] : Array.Empty<decimal>()];
        var scale = ChartHelper.GetNiceYScale((double)drawn.DefaultIfEmpty().Min(), (double)drawn.DefaultIfEmpty().Max(), isMobile ? 4 : 5);
        (_min, _max) = (scale.Min, scale.Max);
        Amounts = BuildAmounts(scale.TickAmount);
        Dates = BuildDates(isMobile ? 4 : 7);

        decimal?[] floor = [.. Points.Select(_ => StartsAtZero ? 0m : (decimal?)_min)];
        if (OnlyKind is null)
        {
            List<(string, string)> bands = [];
            var below = floor;
            foreach (var part in stack)
            {
                decimal?[] top = [.. Points.Select((point, day) => below[day] + (part.On(point) ?? 0m))];
                bands.Add((part.Color, Area(top, below)));
                below = top;
            }
            Bands = bands;
        }
        else if (Parts.Count > 0)
        {
            Bands = [(Parts[0].Color, Area([.. Points.Select(point => StartsAtZero ? Math.Max(0m, point.Total ?? 0m) : point.Total)], floor))];
        }

        if (Parts.Any(part => part.IsOwed))
            OwedClip = Polygon([.. Points.Select((point, day) => point.Total is null ? (0m, 0m) : (tops[day], point.Total.Value))]);
        TotalLine = Line([.. Points.Select(point => point.Total)]);
        CapitalLine = HasCapital ? Line([.. Points.Select(point => point.Capital)]) : null;
        BenchmarkLine = HasBenchmark ? Line([.. Points.Select(point => point.Benchmark)]) : null;
    }

    public TransactionDailyValuesDto Values { get; }
    public IReadOnlyList<TransactionDailyValuePointDto> Points => Values.Points;
    public int Days => Points.Count;
    /// <summary>The held type when there is one; null when several are stacked.</summary>
    public TransactionKindDto? OnlyKind { get; }
    /// <summary>The types with an amount, or an unknown one, on at least one day.</summary>
    public IReadOnlyList<TransactionValuePart> Parts { get; }
    public bool HasCapital { get; }
    public bool HasBenchmark { get; }
    /// <summary>The filled areas, bottom first.</summary>
    public IReadOnlyList<(string Color, string Path)> Bands { get; } = [];
    /// <summary>The striped area between the other parts and the total, as a CSS polygon; null when nothing is owed.</summary>
    public string? OwedClip { get; }
    public string TotalLine { get; }
    public string? CapitalLine { get; }
    public string? BenchmarkLine { get; }
    public IReadOnlyList<TransactionValueChartMark> Amounts { get; }
    public IReadOnlyList<TransactionValueChartMark> Dates { get; }
    /// <summary>Null when the plot has no line at zero, or it is the bottom edge.</summary>
    public double? ZeroPercent => _min < 0 ? TopPercent(0m) : null;
    private bool StartsAtZero { get; }

    /// <summary>The middle of a day.</summary>
    public double LeftPercent(int day) => (day + .5) / Days * 100;

    public double TopPercent(decimal value) => (_max - (double)value) / (_max - _min) * 100;

    public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private List<TransactionValueChartMark> BuildAmounts(int ticks)
    {
        var step = (_max - _min) / ticks;
        return [.. Enumerable.Range(0, ticks + 1).Select(tick => _min + (tick * step))
            .Select(value => new TransactionValueChartMark(AmountLabel(value, step), (_max - value) / (_max - _min) * 100))];
    }

    // The labels ChartHelper gives the other charts.
    private static string AmountLabel(double value, double step)
    {
        if (Math.Abs(value) < step / 1000) return "0";
        if (step >= 1000) return (value / 1000).ToString(Math.Abs(value) < 10_000 ? "0.#" : "0", CultureInfo.InvariantCulture) + "k";
        if (step >= 100) return (value / 1000).ToString("0.0", CultureInfo.InvariantCulture) + "k";
        return value.ToString(step >= 10 ? "N0" : step >= 1 ? "N1" : "N2", CultureInfo.InvariantCulture);
    }

    private List<TransactionValueChartMark> BuildDates(int count)
    {
        // The dates above the chart already name a single day.
        if (Days < 2) return [];
        var step = (Days + count - 1) / count;
        List<TransactionValueChartMark> dates = [];
        for (var day = step / 2; day < Days; day += step)
            dates.Add(new(Days > 2 * 366 ? DateFormatter.FormatMonthYear(Points[day].Date) : DateFormatter.FormatDayMonth(Points[day].Date), LeftPercent(day)));
        return dates;
    }

    private string Y(decimal value) => Number(TopPercent(value) * Height / 100);

    private string Line(decimal?[] values)
    {
        var path = new StringBuilder();
        for (var day = 0; day < values.Length; day++)
        {
            if (values[day] is not decimal value) continue;
            if (day == 0 || values[day - 1] is not decimal previous) path.Append(CultureInfo.InvariantCulture, $"M{day} {Y(value)}");
            else if (previous != value) path.Append(CultureInfo.InvariantCulture, $"H{day}V{Y(value)}");
            if (day == values.Length - 1 || values[day + 1] is null) path.Append(CultureInfo.InvariantCulture, $"H{day + 1}");
        }
        return path.ToString();
    }

    private string Area(decimal?[] top, decimal?[] bottom)
    {
        var path = new StringBuilder();
        for (var start = 0; start < top.Length; start++)
        {
            if (top[start] is null) continue;
            var end = start;
            while (end < top.Length && top[end] is not null) end++;
            path.Append(Line([.. top.Select((value, day) => day >= start && day < end ? value : null)]));
            for (var day = end - 1; day >= start; day--)
                if (day == end - 1 || bottom[day] != bottom[day + 1])
                    path.Append(CultureInfo.InvariantCulture, $"{(day == end - 1 ? "" : $"H{day + 1}")}V{Y(bottom[day]!.Value)}");
            path.Append(CultureInfo.InvariantCulture, $"H{start}Z");
            start = end;
        }
        return path.ToString();
    }

    private string Polygon((decimal Top, decimal Bottom)[] edges)
    {
        List<string> corners = [];
        void Add(int left, decimal value) => corners.Add($"{Number(left * 100d / edges.Length)}% {Number(TopPercent(value))}%");

        for (var day = 0; day < edges.Length; day++)
        {
            if (day == 0 || edges[day].Top != edges[day - 1].Top) Add(day, edges[day].Top);
            if (day == edges.Length - 1 || edges[day].Top != edges[day + 1].Top) Add(day + 1, edges[day].Top);
        }
        for (var day = edges.Length - 1; day >= 0; day--)
        {
            if (day == edges.Length - 1 || edges[day].Bottom != edges[day + 1].Bottom) Add(day + 1, edges[day].Bottom);
            if (day == 0 || edges[day].Bottom != edges[day - 1].Bottom) Add(day, edges[day].Bottom);
        }
        return $"polygon({string.Join(',', corners)})";
    }
}