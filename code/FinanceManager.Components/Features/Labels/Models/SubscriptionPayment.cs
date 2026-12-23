using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>One payment on the calendar: a recorded charge, or an expected one projected from the cadence.</summary>
/// <param name="Currency">Code of the currency <paramref name="Amount"/> is in: the preferred one, or the original one when there is no exchange rate.</param>
/// <param name="OriginalAmount">The amount in <see cref="RecurringTransactionResult.Original"/>'s currency; null when it was not converted.</param>
public sealed record SubscriptionPayment(
    RecurringTransactionResult Subscription,
    DateOnly Date,
    decimal Amount,
    string Currency,
    decimal? OriginalAmount,
    bool IsCharged)
{
    /// <summary>Unique per subscription and day, so the opened row survives a refresh of the list.</summary>
    public string Key => $"{Subscription.PatternId:N}-{Date:yyyyMMdd}";

    /// <summary>Muted and cancelled subscriptions can be shown, but never add to a total.</summary>
    public bool IsActive => !Subscription.IsMuted && !Subscription.IsCancelled;

    public static SubscriptionPayment Charged(RecurringTransactionResult subscription, RecurringCharge charge) =>
        new(subscription, DateOnly.FromDateTime(charge.Date), charge.Amount, charge.Currency, charge.OriginalAmount, IsCharged: true);

    public static SubscriptionPayment Expected(RecurringTransactionResult subscription, DateOnly date) =>
        new(subscription, date, subscription.LastAmount, subscription.Currency, subscription.Original?.LastAmount, IsCharged: false);
}
