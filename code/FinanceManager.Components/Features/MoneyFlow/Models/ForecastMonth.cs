namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>The part of a calendar month that lies in the forecast. Its closing balance is the one of <paramref name="Last"/>.</summary>
public sealed record ForecastMonth(ForecastDay First, ForecastDay Last, IReadOnlyList<ForecastPayment> Payments)
{
    public int DayCount => Last.Offset - First.Offset + 1;

    internal DateOnly CalendarMonth => First.Date.AddDays(1 - First.Date.Day);
    internal readonly record struct PaymentGroup(DateOnly FirstDate, int Start, int End);

    internal IEnumerable<PaymentGroup> PaymentGroups(IReadOnlyList<ForecastDay> days)
    {
        // Anchor groups to the calendar so a refresh that adds a payment or shifts the
        // forecast start keeps an existing payment button in the same group.
        const int daysPerGroup = 5;
        var start = 0;
        for (var offset = First.Offset; offset <= Last.Offset;)
        {
            var date = days[offset].Date;
            var elapsed = (date.Day - 1) % daysPerGroup;
            var endOffset = Math.Min(Last.Offset + 1, offset + daysPerGroup - elapsed);
            var end = start;
            for (; offset < endOffset; offset++) end += days[offset].Payments.Count;
            if (end > start) yield return new PaymentGroup(date.AddDays(-elapsed), start, end);
            start = end;
        }
    }
}