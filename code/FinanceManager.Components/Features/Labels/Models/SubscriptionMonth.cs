using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>
/// The payments of one calendar month. Past days hold recorded charges only; today and later also hold the charges
/// expected from each subscription's cadence.
/// </summary>
/// <param name="Currency">Code of the preferred currency. The totals add only payments in it, so two currencies are never added up.</param>
public sealed record SubscriptionMonth(CalendarMonth Month, DateOnly Today, string Currency, IReadOnlyList<SubscriptionPayment> Payments)
{
    public bool IsCurrent => Month == CalendarMonth.Of(Today);

    public bool IsPast => Month.FirstDay < Today && !IsCurrent;

    public decimal Total => Sum(Payments);

    public decimal ChargedTotal => Sum(Payments.Where(x => x.IsCharged));

    public decimal UpcomingTotal => Sum(Payments.Where(x => !x.IsCharged));

    /// <summary>Currencies of active payments the totals leave out because they have no exchange rate; empty without any.</summary>
    public string LeftOutCurrencies => UnconvertedCurrencies.Describe(Payments.Where(x => x.IsActive).Select(x => x.Currency), Currency);

    public IReadOnlyList<SubscriptionPayment> On(DateOnly date) => Payments.Where(x => x.Date == date).ToList();

    /// <summary>What the active payments among <paramref name="payments"/> come to, one amount per currency: "67.00 PLN + 10.00 USD".</summary>
    public string FormatTotal(IEnumerable<SubscriptionPayment> payments)
    {
        var totals = payments
            .Where(x => x.IsActive)
            .GroupBy(x => x.Currency)
            .OrderBy(x => x.Key != Currency)
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => MoneyFormatter.Format(x.Sum(payment => payment.Amount), x.Key))
            .ToList();
        return totals.Count == 0 ? MoneyFormatter.Format(0m, Currency) : string.Join(" + ", totals);
    }

    private decimal Sum(IEnumerable<SubscriptionPayment> payments) =>
        payments.Where(x => x.IsActive && x.Currency == Currency).Sum(x => x.Amount);

    public static SubscriptionMonth Build(IEnumerable<RecurringTransactionResult> subscriptions, CalendarMonth month, DateOnly today, string currency)
    {
        List<SubscriptionPayment> payments = [];
        foreach (var subscription in subscriptions)
        {
            payments.AddRange(subscription.Charges
                .Select(charge => SubscriptionPayment.Charged(subscription, charge))
                .Where(payment => CalendarMonth.Of(payment.Date) == month));
            // Past days hold recorded charges only, so an expected payment never lands before today.
            var start = month.FirstDay > today ? month.FirstDay : today;
            payments.AddRange(ExpectedDates(subscription, start)
                .TakeWhile(date => date < month.AddMonths(1).FirstDay)
                .Select(date => SubscriptionPayment.Expected(subscription, date)));
        }

        return new(month, today, currency, InOrder(payments));
    }

    /// <summary>
    /// The first payment each subscription still expects, today included, however far away it is. A subscription without
    /// one, such as a cancelled one, is left out.
    /// </summary>
    public static IReadOnlyList<SubscriptionPayment> NextPayments(IEnumerable<RecurringTransactionResult> subscriptions, DateOnly today) =>
        InOrder(subscriptions.SelectMany(subscription => ExpectedDates(subscription, today)
            .Take(1)
            .Select(date => SubscriptionPayment.Expected(subscription, date))));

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

    private static List<SubscriptionPayment> InOrder(IEnumerable<SubscriptionPayment> payments) =>
        payments
            .OrderBy(x => x.Date)
            .ThenByDescending(x => x.Amount)
            .ThenBy(x => x.Subscription.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The expected dates from <paramref name="start"/> on. The sequence has no end; callers take what they need.</summary>
    private static IEnumerable<DateOnly> ExpectedDates(RecurringTransactionResult subscription, DateOnly start)
    {
        var last = subscription.LastChargeDate;
        if (subscription.IsCancelled || last == default) yield break;
        // A cadence this build does not know never moves forward; without this the loop below would not end.
        if (subscription.Cadence.Advance(last) <= last) yield break;

        // Counted from the last charge, not from the server's next date: that one is always after today, so it skips a payment
        // due today, and it may already be cut to a shorter month (31 Jan, 28 Feb, 31 Mar).
        for (var period = 1; ; period++)
        {
            var date = DateOnly.FromDateTime(subscription.Cadence.Advance(last, period));
            if (date >= start) yield return date;
        }
    }
}