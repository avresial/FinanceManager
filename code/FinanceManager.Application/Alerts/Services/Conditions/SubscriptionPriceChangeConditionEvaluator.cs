using FinanceManager.Application.Alerts.Models;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Labels.Entities;
using System.Globalization;

namespace FinanceManager.Application.Alerts.Services.Conditions;

/// <summary>
/// Matches subscriptions whose price changed since the last payment the alert has checked. The alert remembers that payment for
/// every subscription, so a change is new when it was not there at the last check, however late its payments were imported.
/// </summary>
public sealed class SubscriptionPriceChangeConditionEvaluator : IAlertConditionEvaluator
{
    public AlertType AlertType => AlertType.SubscriptionPriceChange;

    public AlertConditionResult Evaluate(FinancialAlert alert, AlertEvaluationSnapshot snapshot)
    {
        var inv = CultureInfo.InvariantCulture;
        var remembered = CheckedSubscriptions.Read(alert.LastTriggeredConditionFingerprint);
        var current = new Dictionary<string, CheckedSubscription>();
        var changes = new List<(RecurringTransactionResult Sub, decimal From, decimal Delta, bool IsNew)>();

        foreach (var sub in snapshot.Subscriptions.Where(x => alert.SubscriptionId is not Guid target || x.PatternId == target))
        {
            if (sub.PreviousAmount <= 0m) continue;

            var id = CheckedSubscription.IdOf(sub.PatternId);
            var lastCheck = remembered.GetValueOrDefault(id);
            var from = GetPriceToCompareWith(sub, lastCheck, snapshot.EvaluationDate);
            var delta = sub.LastAmount - from;
            var matches = delta != 0m && Matches(alert, delta);
            var wasReported = lastCheck?.Comparison is { IsReported: true } comparison
                && lastCheck.LastChargeDate == sub.LastChargeDate
                && comparison.From == from
                && comparison.To == sub.LastAmount;
            if (matches) changes.Add((sub, from, delta, !wasReported));

            // Without any difference between the prices there is nothing a later check could see differently.
            var isPlain = from == sub.LastAmount && sub.PreviousAmount == sub.LastAmount;
            current[id] = new(id, sub.LastChargeDate, isPlain ? null : new(from, sub.LastAmount, wasReported || matches));
        }

        var absent = remembered.Values.Where(x => !current.ContainsKey(x.Id) && IsTarget(alert, x.Id));
        var fingerprint = CheckedSubscriptions.Write(current.Values, absent);

        if (changes.Count == 0)
        {
            return new AlertConditionResult(
                false, 0m, fingerprint, "No subscription price change currently matches the condition.", new Dictionary<string, string>())
            {
                IsNew = false
            };
        }

        // The alert names what is new: a change that was already reported may be larger.
        var top = changes.OrderByDescending(x => x.IsNew).ThenByDescending(x => Math.Abs(x.Delta)).First();
        var message = $"Subscription '{top.Sub.Name}' price changed from {top.From.ToString("N2", inv)} to {top.Sub.LastAmount.ToString("N2", inv)}";
        var context = new Dictionary<string, string>
        {
            ["PatternId"] = top.Sub.PatternId.ToString(),
            ["SubscriptionName"] = top.Sub.Name,
            ["PreviousAmount"] = top.From.ToString("F2", inv),
            ["LastAmount"] = top.Sub.LastAmount.ToString("F2", inv),
            ["PriceDelta"] = top.Delta.ToString("F2", inv),
            ["LastChargeDate"] = top.Sub.LastChargeDate.ToString("yyyy-MM-dd", inv)
        };

        return new AlertConditionResult(true, top.Delta, fingerprint, message, context, OccurrenceCount: changes.Count) { IsNew = top.IsNew };
    }

    /// <summary>The price the last payment is compared with; the last price itself when nothing in it is new.</summary>
    private static decimal GetPriceToCompareWith(RecurringTransactionResult sub, CheckedSubscription? lastCheck, DateTime today)
    {
        // Never checked, as with a new alert: only a change in the latest payment counts, and only a recent one.
        if (lastCheck is null)
            return sub.LastChargeDate >= today.Date.AddMonths(-1) ? sub.PreviousAmount : sub.LastAmount;

        if (lastCheck.Comparison is CheckedPrice comparison
            && lastCheck.LastChargeDate == sub.LastChargeDate
            && comparison.To == sub.LastAmount)
            return comparison.From;

        // A payment was deleted, so what is last now was checked before.
        if (sub.LastChargeDate < lastCheck.LastChargeDate) return sub.LastAmount;

        if (sub.CurrentPriceSince > lastCheck.LastChargeDate)
            return sub.Charges.LastOrDefault(x => x.Date <= lastCheck.LastChargeDate)?.Amount ?? sub.PreviousAmount;

        // Amounts that vary a little are not a changed price: only the last two payments are compared.
        return sub.PreviousAmount;
    }

    private static bool IsTarget(FinancialAlert alert, string id) =>
        alert.SubscriptionId is not Guid target || CheckedSubscription.IdOf(target) == id;

    private static bool Matches(FinancialAlert alert, decimal delta) => alert.Threshold switch
    {
        0m when alert.ComparisonOperator == AlertComparisonOperator.GreaterThan => delta > 0m,
        0m when alert.ComparisonOperator == AlertComparisonOperator.NotEqual => delta != 0m,
        _ => AlertComparison.Matches(delta, alert.ComparisonOperator, alert.Threshold)
    };
}