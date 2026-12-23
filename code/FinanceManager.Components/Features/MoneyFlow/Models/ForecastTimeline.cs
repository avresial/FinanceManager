using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>
/// Everything the Cash flow forecast page says about a forecast, worked out without any UI. Balances are the ones of the
/// forecast series; they are never added up again from the payments.
/// </summary>
public sealed class ForecastTimeline
{
    // No primary constructor: the later values are worked out from the earlier ones, in this order.
    private ForecastTimeline(CashFlowForecast forecast, DateOnly today, IReadOnlyList<ForecastDay> history, IReadOnlyList<ForecastDay> days)
    {
        StartsToday = days[0].Date == today;
        Currency = forecast.Currency;
        SkippedCurrencies = forecast.SkippedCurrencies ?? [];
        History = history;
        Days = days;
        Payments = [.. days.SelectMany(day => day.Payments)];
        Lowest = FindLowest(days);
        BelowZero = FindBelowZero(days);
        Months = FindMonths(days);
        Rows = FindRows(Payments);
        Answer = FindAnswer();
    }

    public string Currency { get; }
    public IReadOnlyList<string> SkippedCurrencies { get; }

    /// <summary>The days before the forecast starts, oldest first.</summary>
    public IReadOnlyList<ForecastDay> History { get; }

    /// <summary>The forecast, one entry per day. The index is the offset, so the first one holds the current balance.</summary>
    public IReadOnlyList<ForecastDay> Days { get; }

    /// <summary>Every payment by date; income comes before the payments of the same day.</summary>
    public IReadOnlyList<ForecastPayment> Payments { get; }

    /// <summary>The first days in a row with the lowest balance.</summary>
    public ForecastPeriod Lowest { get; }
    public IReadOnlyList<ForecastPeriod> BelowZero { get; }

    /// <summary>The calendar months from tomorrow to the last day.</summary>
    public IReadOnlyList<ForecastMonth> Months { get; }
    public IReadOnlyList<ForecastRow> Rows { get; }

    /// <summary>Null when nothing is expected: a balance that cannot change is no answer.</summary>
    public ForecastAnswer? Answer { get; }

    public ForecastDay Start => Days[0];

    /// <summary>False for a saved forecast of an earlier day, which must not call its first day today.</summary>
    public bool StartsToday { get; }
    public string StartName => StartsToday ? "Today" : DateFormatter.FormatDayMonth(Start.Date);
    public int HorizonDays => Days.Count - 1;

    /// <summary>False when the balance of the first day is missing: there is then nothing true to show.</summary>
    public static bool CanCreate(CashFlowForecast forecast) =>
        forecast.ForecastSeries.Any(point => DateOnly.FromDateTime(point.DateTime) == DateOnly.FromDateTime(forecast.AsOfDate));

    public static ForecastTimeline Create(CashFlowForecast forecast, DateOnly today)
    {
        if (!CanCreate(forecast)) throw new ArgumentException("The forecast has no balance for its first day.", nameof(forecast));

        var start = DateOnly.FromDateTime(forecast.AsOfDate);
        var past = Balances(forecast.HistoricalSeries);
        var future = Balances(forecast.ForecastSeries);
        var payments = CreatePayments(forecast.ExpectedTransactions, start, forecast.HorizonDays).ToLookup(payment => payment.Offset);

        // A day without a point keeps the balance of the day before it.
        List<ForecastDay> history = [];
        var balance = 0m;
        var firstPast = past.Count == 0 ? start : past.Keys.Min();
        for (var date = firstPast; date < start; date = date.AddDays(1))
        {
            balance = past.GetValueOrDefault(date, balance);
            history.Add(new ForecastDay(date.DayNumber - start.DayNumber, date, balance, []));
        }

        List<ForecastDay> days = [];
        for (var offset = 0; offset <= forecast.HorizonDays; offset++)
        {
            var date = start.AddDays(offset);
            balance = future.GetValueOrDefault(date, balance);
            days.Add(new ForecastDay(offset, date, balance, [.. payments[offset]]));
        }

        return new ForecastTimeline(forecast, today, history, days);
    }

    /// <summary>The next day with a payment after <paramref name="offset"/>, or null.</summary>
    public ForecastDay? PaymentDayAfter(int offset) => Days.FirstOrDefault(day => day.Offset > offset && day.Payments.Count > 0);

    /// <summary>The last day with a payment before <paramref name="offset"/>, or null.</summary>
    public ForecastDay? PaymentDayBefore(int offset) => Days.LastOrDefault(day => day.Offset < offset && day.Payments.Count > 0);

    private static Dictionary<DateOnly, decimal> Balances(IEnumerable<TimeSeriesModel> series) => series
        .GroupBy(point => DateOnly.FromDateTime(point.DateTime))
        .ToDictionary(points => points.Key, points => points.MaxBy(point => point.DateTime)!.Value);

    private static IEnumerable<ForecastPayment> CreatePayments(IEnumerable<CashFlowForecastTransaction> transactions, DateOnly start, int horizonDays)
    {
        // Compared with the time before of the same pattern, never of the same name.
        Dictionary<Guid, decimal> lastAmounts = [];
        foreach (var transaction in transactions
                     .OrderBy(transaction => transaction.Date.Date)
                     .ThenByDescending(transaction => transaction.Amount > 0m)
                     .ThenBy(transaction => transaction.Description, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(transaction => transaction.PatternId))
        {
            var date = DateOnly.FromDateTime(transaction.Date);
            var offset = date.DayNumber - start.DayNumber;
            if (offset < 1 || offset > horizonDays) continue;

            var isRepeat = lastAmounts.TryGetValue(transaction.PatternId, out var last) && last == transaction.Amount;
            lastAmounts[transaction.PatternId] = transaction.Amount;
            yield return new ForecastPayment(transaction.PatternId, transaction.Description, transaction.Amount, transaction.Cadence, date, offset, isRepeat);
        }
    }

    private static ForecastPeriod FindLowest(IReadOnlyList<ForecastDay> days)
    {
        var first = days.MinBy(day => day.Balance)!;
        return new ForecastPeriod(first, days.Skip(first.Offset).TakeWhile(day => day.Balance == first.Balance).Last());
    }

    private static List<ForecastPeriod> FindBelowZero(IReadOnlyList<ForecastDay> days)
    {
        List<ForecastPeriod> periods = [];
        foreach (var day in days.Where(day => day.Balance < 0m))
        {
            if (periods.Count > 0 && periods[^1].Last.Offset == day.Offset - 1) periods[^1] = periods[^1] with { Last = day };
            else periods.Add(new ForecastPeriod(day, day));
        }

        return periods;
    }

    private static List<ForecastMonth> FindMonths(IReadOnlyList<ForecastDay> days) =>
    [
        .. days.Skip(1)
            .GroupBy(day => (day.Date.Year, day.Date.Month))
            .Select(month => new ForecastMonth(month.First(), month.Last(), [.. month.SelectMany(day => day.Payments)]))
    ];

    // Weekly payments first, because they have no day of the month; the others in the order of their day.
    private static List<ForecastRow> FindRows(IReadOnlyList<ForecastPayment> payments)
    {
        static int DayOf(ForecastPayment payment) => payment.Cadence == RecurringCadence.Weekly ? 0 : payment.Date.Day;

        List<ForecastRow> rows = [];
        var previousDay = 0;
        foreach (var pattern in payments.GroupBy(payment => payment.PatternId).OrderBy(pattern => DayOf(pattern.First())))
        {
            var first = pattern.First();
            var day = DayOf(first);
            rows.Add(new ForecastRow(first.PatternId, day == previousDay ? null : day, first.Name, NoteFor(first), first.Amount, [.. pattern]));
            previousDay = day;
        }

        return rows;
    }

    private static string? NoteFor(ForecastPayment payment) => payment.Cadence switch
    {
        RecurringCadence.Weekly => payment.Date.ToString("dddd", DateFormatter.Culture) + "s",
        RecurringCadence.Monthly => null,
        _ => payment.Cadence.ToString()
    };

    private ForecastAnswer? FindAnswer()
    {
        if (Payments.Count == 0) return null;

        var last = Days[^1];
        var ending = Lowest.Last == last
            ? null
            : Days[Lowest.Last.Offset + 1].Payments.Where(payment => payment.IsIncome).MaxBy(payment => payment.Amount);
        var before = ending is null ? "." : $", before {ending.Name} on {DateFormatter.FormatDayMonth(ending.Date)}.";
        var when = Lowest.Last.Offset == 0 && StartsToday ? "today" : $"on {ForecastText.Span(Lowest.First.Date, Lowest.Last.Date)}";
        var lowest = $"Lowest {MoneyFormatter.FormatNumber(Lowest.First.Balance)}";

        if (BelowZero.Count == 0)
        {
            return Lowest.First.Balance == 0m
                ? new ForecastAnswer($"Reaches zero {when}{before}", string.Empty, false)
                : new ForecastAnswer($"Stays above zero until {DateFormatter.FormatDayMonth(last.Date)}.", $"{lowest} {when}{before}", false);
        }

        // Dates that the headline already gives are not repeated.
        var isWholePeriod = BelowZero is [var only] && only == Lowest;
        return new ForecastAnswer(BelowZeroHeadline(last), isWholePeriod ? lowest + before : $"{lowest} {when}{before}", true);
    }

    private string BelowZeroHeadline(ForecastDay last)
    {
        string When(ForecastPeriod period)
        {
            if (period.First.Offset == 0) return $"until {DateFormatter.FormatDayMonth(period.Last.Date)}";
            if (period.Last == last) return $"from {DateFormatter.FormatDayMonth(period.First.Date)}";
            var span = ForecastText.Span(period.First.Date, period.Last.Date);
            return period.First == period.Last ? $"on {span}" : span;
        }

        return BelowZero switch
        {
            [var only] when only.First.Offset == 0 && only.Last == last => $"Stays below zero until {DateFormatter.FormatDayMonth(last.Date)}.",
            [var only] => $"Below zero {When(only)}.",
            [var first, var second] => $"Below zero {When(first)} and {When(second)}.",
            [var first, ..] => $"Below zero {BelowZero.Count} times, first {When(first)}.",
            [] => string.Empty
        };
    }
}