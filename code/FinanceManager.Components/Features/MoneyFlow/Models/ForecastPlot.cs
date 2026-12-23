using FinanceManager.Components.Shared.Helpers;
using System.Globalization;
using System.Text;

namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>
/// The step chart: one unit per day from left to right, 0 to 100 from top to bottom. The forecast starts at 0 with tomorrow; today
/// is the last step of the past.
/// </summary>
public sealed class ForecastPlot
{
    private const double _labelHeight = 16;
    private const double _characterWidth = 7.2;

    private readonly double _top;
    private readonly double _bottom;

    // No primary constructor: the scale must be known before anything is drawn with it.
    private ForecastPlot(ForecastTimeline timeline, ForecastPlotLayout layout)
    {
        // Only days that can be seen set the scale, the past ones included.
        var seenDays = layout.PastWidth / layout.DayWidth(timeline.HorizonDays);
        var seen = timeline.History.Where(day => day.Offset > -seenDays).Concat(timeline.Days).Select(day => (double)day.Balance).ToList();
        var highest = seen.Max();
        var lowest = Math.Min(0, seen.Min());
        _top = Math.Max(0, highest) * 1.02;
        if (_top == 0 && lowest == 0) _top = 1;
        var room = layout.RoomBelowZero / layout.Height;
        _bottom = lowest < 0 ? lowest - (_top - lowest) * room / (1 - room) : 0;

        Zero = Y(0);
        HasZeroLine = lowest < 0;
        HasBelowZero = timeline.BelowZero.Count > 0;
        PastDays = timeline.History.Count + 1;
        Marked = HasBelowZero ? timeline.BelowZero[0].First : timeline.Lowest.First;

        var past = timeline.History.Append(timeline.Start).ToList();
        PastLine = Steps(past, $"M{Number(-past.Count)} {Number(Y(past[0].Balance))}");
        PastArea = $"{PastLine}V{Number(Zero)}H{Number(-past.Count)}Z";
        Line = Steps(timeline.Days.Skip(1), $"M0 {Number(Y(timeline.Start.Balance))}");
        Area = $"{Line}V{Number(Zero)}H0Z";
        Labels = layout.HasLabels && timeline.Payments.Count > 0 ? CreateLabels(timeline, layout) : [];
    }

    public string PastLine { get; }
    public string PastArea { get; }
    public string Line { get; }
    public string Area { get; }

    /// <summary>The number of days in the past part, today included.</summary>
    public int PastDays { get; }

    /// <summary>Height of the zero line.</summary>
    public double Zero { get; }

    /// <summary>Whether a balance below zero is drawn, past ones included, so zero is not the bottom of the chart.</summary>
    public bool HasZeroLine { get; }

    /// <summary>Whether the forecast itself falls below zero. Only this is a warning.</summary>
    public bool HasBelowZero { get; }

    /// <summary>The first day below zero or else the first day of the lowest balance.</summary>
    public ForecastDay Marked { get; }
    public IReadOnlyList<ForecastPlotLabel> Labels { get; }

    public static ForecastPlot Create(ForecastTimeline timeline, ForecastPlotLayout layout) => new(timeline, layout);

    public double Y(decimal balance) => (_top - (double)balance) / (_top - _bottom) * 100;

    public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private string Steps(IEnumerable<ForecastDay> days, string start)
    {
        var path = new StringBuilder(start);
        foreach (var day in days)
            path.Append('V').Append(Number(Y(day.Balance))).Append('H').Append(day.Offset.ToString(CultureInfo.InvariantCulture));
        return path.ToString();
    }

    // A text is written only where it touches neither the line, the zero line, the edge nor another text.
    private List<ForecastPlotLabel> CreateLabels(ForecastTimeline timeline, ForecastPlotLayout layout)
    {
        List<ForecastPlotLabel> labels = [];
        List<(double Left, double Right, double Top, double Bottom)> used = [];
        var dayWidth = layout.DayWidth(timeline.HorizonDays);
        double PixelY(decimal balance) => Y(balance) * layout.Height / 100;
        var zero = PixelY(0);

        var markX = (Marked.Offset - .5) * dayWidth;
        var markY = PixelY(Marked.Balance);
        used.Add((markX - 8, markX + 8, markY - 6, markY + 6));

        var startY = PixelY(timeline.Start.Balance);
        var floor = HasZeroLine && startY < zero ? zero : layout.Height;
        var recent = timeline.History.TakeLast((int)Math.Ceiling(50 / dayWidth));
        if (startY + 23 < floor && recent.All(day => PixelY(day.Balance) < startY + 7))
            labels.Add(new ForecastPlotLabel(timeline.StartName, 0, true, 0, Y(timeline.Start.Balance), 7, false, false));

        if (HasBelowZero)
            Add(timeline.Answer!.Headline.TrimEnd('.'), true, true, [(Marked.Offset - 1, false, 3, 0m, -22)]);
        else if (Marked.Balance != 0m)
        {
            Add($"Lowest {MoneyFormatter.FormatNumber(Marked.Balance)}", true, false,
                [(Marked.Offset - 1, false, 3, Marked.Balance, 7), (Marked.Offset, true, 6, Marked.Balance, 7)]);
        }

        var written = HasBelowZero ? (decimal?)null : Marked.Balance;
        foreach (var month in timeline.Months)
        {
            var balance = month.Last.Balance;
            if (balance == written || month.DayCount * dayWidth < 84) continue;
            written = balance;
            Add(MoneyFormatter.FormatNumber(balance), false, balance < 0m,
                [(month.Last.Offset, true, 6, balance, 7), (month.Last.Offset, true, 6, balance, -23)]);
        }

        return labels;

        void Add(string text, bool isStrong, bool isNegative, ReadOnlySpan<(int Edge, bool EndsAtEdge, double Gap, decimal Balance, double Shift)> places)
        {
            var width = text.Length * _characterWidth + 2;
            foreach (var (edge, endsAtEdge, gap, balance, shift) in places)
            {
                var left = endsAtEdge ? edge * dayWidth - gap - width : edge * dayWidth + gap;
                var top = PixelY(balance) + shift;
                if (!IsFree(left, left + width, top, top + _labelHeight)) continue;
                used.Add((left, left + width, top, top + _labelHeight));
                labels.Add(new ForecastPlotLabel(text, edge, endsAtEdge, gap, Y(balance), shift, isStrong, isNegative));
                return;
            }
        }

        bool IsFree(double left, double right, double top, double bottom)
        {
            if (left < 2 || right > layout.Width - layout.PastWidth || bottom > layout.Height - 1 || top < -8) return false;
            if (HasZeroLine && top < zero + 1 && bottom > zero - 1) return false;
            var first = (int)Math.Floor(left / dayWidth) + 1;
            var line = timeline.Days.Skip(first).Take((int)Math.Ceiling(right / dayWidth) + 1 - first).Select(day => PixelY(day.Balance)).ToList();
            if (line.Max() > top - 1 && line.Min() < bottom + 1) return false;
            return !used.Any(other => other.Left < right && left < other.Right && other.Top < bottom && top < other.Bottom);
        }
    }
}