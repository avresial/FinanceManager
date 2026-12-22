using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Labels.Models;

/// <summary>One payment on the calendar: a recorded charge, or an expected one projected from the cadence.</summary>
public sealed record SubscriptionPayment(RecurringTransactionResult Subscription, DateOnly Date, decimal Amount, bool IsCharged)
{
    /// <summary>Unique per subscription and day, so the opened row survives a refresh of the list.</summary>
    public string Key => $"{Subscription.PatternId:N}-{Date:yyyyMMdd}";

    /// <summary>Muted and cancelled subscriptions can be shown, but never add to a total.</summary>
    public bool CountsTowardsTotals => !Subscription.IsMuted && !Subscription.IsCancelled;
}