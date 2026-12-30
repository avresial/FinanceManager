using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.MoneyFlow;

internal readonly record struct RateCalculationPeriod(DateTime Start, DateTime End)
{
    public static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    // Include the previous week so a range beginning on a non-publishing day can use the prior quote.
    public DateTime FxStart => Start.Date.AddDays(-Math.Min(7, (Start.Date - DateTime.MinValue).Days));

    /// <summary>
    /// The days that need a rate, so a caller's open-ended range never becomes a day-by-day FX series. Starts no later than
    /// today, because no rate is published for a future entry and the latest known one is carried to it.
    /// </summary>
    public static RateCalculationPeriod Covering(IReadOnlyCollection<DateTime> dates)
    {
        var first = dates.Min().Date;
        var today = DateTime.UtcNow.Date;
        return new(first < today ? first : today, dates.Max().Date);
    }

    public static int MonthIndex(DateTime date) => date.Year * 12 + date.Month;

    public RateCalculationPeriod[] SplitByMonth()
    {
        var count = MonthIndex(End) - MonthIndex(Start) + 1;
        var firstMonth = CalendarMonth.Of(Start);
        var periods = new RateCalculationPeriod[count];
        for (var index = 0; index < count; index++)
        {
            var month = firstMonth.AddMonths(index);
            periods[index] = new(
                index == 0 ? Start : month.Start(),
                index == count - 1 ? End : month.EndInclusive());
        }

        return periods;
    }
}