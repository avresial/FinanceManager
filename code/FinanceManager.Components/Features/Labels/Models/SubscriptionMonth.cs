using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>
/// The payments of one calendar month. Past days hold recorded charges only; today and later also hold the charges
/// expected from each subscription's cadence.
/// </summary>
public sealed record SubscriptionMonth(CalendarMonth Month, DateOnly Today, IReadOnlyList<SubscriptionPayment> Payments)
{
    public bool IsCurrent => Month == CalendarMonth.Of(Today);

    public bool IsPast => Month.FirstDay < Today && !IsCurrent;

    public decimal Total => Sum(Payments);

    public decimal ChargedTotal => Sum(Payments.Where(x => x.IsCharged));

    public decimal UpcomingTotal => Sum(Payments.Where(x => !x.IsCharged));

    public IReadOnlyList<SubscriptionPayment> On(DateOnly date) => Payments.Where(x => x.Date == date).ToList();

    public static decimal Sum(IEnumerable<SubscriptionPayment> payments) =>
        payments.Where(x => x.CountsTowardsTotals).Sum(x => x.Amount);

    public static SubscriptionMonth Build(IEnumerable<RecurringTransactionResult> subscriptions, CalendarMonth month, DateOnly today)
    {
        List<SubscriptionPayment> payments = [];
        foreach (var subscription in subscriptions)
        {
            payments.AddRange(subscription.Charges
                .Select(charge => new SubscriptionPayment(subscription, DateOnly.FromDateTime(charge.Date), charge.Amount, IsCharged: true))
                .Where(payment => CalendarMonth.Of(payment.Date) == month));
            payments.AddRange(ExpectedDates(subscription, month, today)
                .Select(date => new SubscriptionPayment(subscription, date, subscription.LastAmount, IsCharged: false)));
        }

        return new(month, today, payments
            .OrderBy(x => x.Date)
            .ThenByDescending(x => x.Amount)
            .ThenBy(x => x.Subscription.Name, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    /// <summary>The month of the oldest recorded charge, which is as far back as the calendar goes; the current month without any.</summary>
    public static CalendarMonth Earliest(IEnumerable<RecurringTransactionResult> subscriptions, DateOnly today)
    {
        var oldest = subscriptions
            .SelectMany(x => x.Charges)
            .Select(x => DateOnly.FromDateTime(x.Date))
            .Append(today)
            .Min();
        return CalendarMonth.Of(oldest);
    }

    private static IEnumerable<DateOnly> ExpectedDates(RecurringTransactionResult subscription, CalendarMonth month, DateOnly today)
    {
        var next = subscription.NextExpectedChargeDate;
        if (subscription.IsCancelled || next == default) yield break;
        // A cadence this build does not know never moves forward; without this the loop below would not end.
        if (subscription.Cadence.Advance(next) <= next) yield break;

        // The server's next charge is always after today, so a payment due today sits one period earlier.
        var dueToday = subscription.Cadence.Advance(next, -1);
        if (DateOnly.FromDateTime(dueToday) == today
            && dueToday.Date > subscription.LastChargeDate.Date
            && month == CalendarMonth.Of(today))
            yield return today;

        // Every date is counted from the same start, so a charge on the 31st returns to the 31st after a shorter month.
        var end = month.AddMonths(1).FirstDay;
        for (var period = 0; ; period++)
        {
            var date = DateOnly.FromDateTime(subscription.Cadence.Advance(next, period));
            if (date >= end) yield break;
            if (date >= month.FirstDay && date >= today) yield return date;
        }
    }
}