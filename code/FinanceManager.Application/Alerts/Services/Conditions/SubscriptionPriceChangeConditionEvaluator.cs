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
            var lastCheck = remembered.ById.GetValueOrDefault(id);
            // With an incomplete memory, a forgotten subscription may have been reported already: better to miss a change than to repeat it.
            var from = lastCheck is null && remembered.IsIncomplete
                ? sub.LastAmount
                : GetPriceToCompareWith(sub, lastCheck, snapshot.EvaluationDate);
            var delta = sub.LastAmount - from;
            var matches = delta != 0m && Matches(alert, delta);
            var wasReported = lastCheck?.Comparison is { IsReported: true } && lastCheck.LastChargeDate == sub.LastChargeDate;
            if (matches) changes.Add((sub, from, delta, !wasReported));
            // A change that did not match is kept too: a threshold that is changed later is compared with it.
            current[id] = new(id, sub.LastChargeDate, delta == 0m ? null : new(from, wasReported || matches));
        }

        var absent = remembered.ById.Values.Where(x => !current.ContainsKey(x.Id) && IsTarget(alert, x.Id));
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
            ["CurrencyCode"] = top.Sub.Currency,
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

        // The last payment was checked before, so nothing in it is new: an older one was added, or a later one deleted.
        if (sub.LastChargeDate <= lastCheck.LastChargeDate)
            return sub.LastChargeDate == lastCheck.LastChargeDate && lastCheck.Comparison is CheckedPrice comparison
                ? comparison.From
                : sub.LastAmount;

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