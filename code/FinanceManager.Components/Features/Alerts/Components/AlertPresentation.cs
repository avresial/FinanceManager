using FinanceManager.Application.Alerts.Models;
using FinanceManager.Components.Shared.Helpers;
using FinanceManager.Components.Shared.Services;
using FinanceManager.Domain.Alerts.Dtos;
using FinanceManager.Domain.Alerts.Enums;
using MudBlazor;

namespace FinanceManager.Components.Features.Alerts.Components;

public static class AlertPresentation
{
    /// <summary>What an alert is called in <see cref="StatusMessages"/>, so every page leaves out one that was deleted.</summary>
    public static object KeyOf(Guid alertId) => ("alert", alertId);

    public static int OccurrenceCount(AlertEvaluationOutcome outcome) =>
        outcome.OccurrenceCount > 0
            ? outcome.OccurrenceCount
            : outcome.MatchingTransactionCount > 0
                ? outcome.MatchingTransactionCount
                : outcome.MatchingTransactions?.Count ?? 0;

    public static string OccurrenceLabel(AlertEvaluationOutcome outcome)
    {
        var count = OccurrenceCount(outcome);
        return $"{count} {(count == 1 ? "match" : "matches")}";
    }

    /// <summary>Observed value and threshold, each with the alert's currency code so alerts in different currencies read apart.</summary>
    public static string ComparisonDetail(AlertEvaluationOutcome outcome)
    {
        var code = outcome.Context is not null && outcome.Context.TryGetValue("CurrencyCode", out var value) && !string.IsNullOrWhiteSpace(value)
            ? $" {value}"
            : string.Empty;
        return $"{MoneyFormatter.FormatNumber(outcome.CurrentValue)}{code} {ComparisonSymbol(outcome.ComparisonOperator)} {MoneyFormatter.FormatNumber(outcome.Threshold)}{code}";
    }

    public static string ComparisonSymbol(AlertComparisonOperator comparison) => comparison switch
    {
        AlertComparisonOperator.GreaterThan => ">",
        AlertComparisonOperator.GreaterThanOrEqual => ">=",
        AlertComparisonOperator.LessThan => "<",
        AlertComparisonOperator.LessThanOrEqual => "<=",
        AlertComparisonOperator.Equal => "=",
        AlertComparisonOperator.NotEqual => "!=",
        _ => comparison.ToString()
    };

    // Presets of the transaction log's range menu, from the shortest to the longest window they can open on.
    private static readonly string[] _logRangePresets = ["Month", "1M", "3M", "6M", "YTD"];

    /// <summary>
    /// Opens the transaction log filtered to the transaction's text and currency; its description is preferred so counterparty
    /// names stay out of URLs. The range always contains the posting date: the narrowest preset that reaches it, or an explicit
    /// start day when the transaction is older than every preset (the log opens on its three-month default otherwise).
    /// </summary>
    public static string TransactionHref(AlertTransactionReference transaction, DateTime? now = null)
    {
        var term = !string.IsNullOrWhiteSpace(transaction.Description) ? transaction.Description : transaction.ContractorDetails;
        var parameters = new List<string>();
        if (!string.IsNullOrWhiteSpace(term))
            parameters.Add($"search={Uri.EscapeDataString(term.Trim())}");
        if (!string.IsNullOrWhiteSpace(transaction.CurrencyCode))
            parameters.Add($"currency={Uri.EscapeDataString(transaction.CurrencyCode)}");
        parameters.Add(RangeParameter(transaction.PostingDate, now ?? DateTime.UtcNow));

        return $"/Transactions?{string.Join('&', parameters)}";
    }

    private static string RangeParameter(DateTime postingDate, DateTime now)
    {
        string? best = null;
        var bestStart = DateTime.MinValue;
        foreach (var preset in _logRangePresets)
        {
            var start = DateRangeHelper.GetRange(preset, null, null, now, now, now).Start.Date;
            if (start > postingDate.Date || start <= bestStart) continue;
            best = preset;
            bestStart = start;
        }

        return best is null
            ? $"from={postingDate.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"
            : $"range={best}";
    }

    public static string TransactionTitle(AlertTransactionReference transaction) =>
        !string.IsNullOrWhiteSpace(transaction.ContractorDetails)
            ? transaction.ContractorDetails
            : string.IsNullOrWhiteSpace(transaction.Description)
                ? "Transaction"
                : transaction.Description;

    public static string TransactionLabel(AlertTransactionReference transaction)
    {
        var title = TransactionTitle(transaction);
        return string.Equals(title, "Transaction", StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(transaction.ContractorDetails)
            && string.IsNullOrWhiteSpace(transaction.Description)
            ? $"Transaction on {DateFormatter.Format(transaction.PostingDate)}"
            : $"{title} · {DateFormatter.Format(transaction.PostingDate)}";
    }

    public static string TransactionAriaLabel(AlertTransactionReference transaction) =>
        $"Inspect {TransactionLabel(transaction)}";

    public static string TypeLabel(AlertType type) => type switch
    {
        AlertType.AccountBalance => "Cash balance",
        AlertType.CategorySpending => "Category spending",
        AlertType.MerchantSpending => "Merchant spending",
        AlertType.LargeTransaction => "Large transaction",
        AlertType.SubscriptionPriceChange => "Subscription price change",
        _ => type.ToString()
    };

    /// <summary>Typographic operator for the alert list; <see cref="ComparisonSymbol"/> is the ASCII form used in evaluation details.</summary>
    public static string ComparisonLabel(AlertComparisonOperator comparison) => comparison switch
    {
        AlertComparisonOperator.GreaterThan => ">",
        AlertComparisonOperator.GreaterThanOrEqual => "≥",
        AlertComparisonOperator.LessThan => "<",
        AlertComparisonOperator.LessThanOrEqual => "≤",
        AlertComparisonOperator.Equal => "=",
        AlertComparisonOperator.NotEqual => "≠",
        _ => comparison.ToString()
    };

    public static string PeriodLabel(AlertEvaluationPeriod period) => period switch
    {
        AlertEvaluationPeriod.CurrentMonth => "This month",
        AlertEvaluationPeriod.Last30Days => "Last 30 days",
        AlertEvaluationPeriod.Last7Days => "Last 7 days",
        AlertEvaluationPeriod.AllTime => "All time",
        _ => period.ToString()
    };

    /// <summary>
    /// A cash alert that cannot run until the user picks a currency: none is stored (migrated from an account scope), or the
    /// stored one is not in the currency catalog. <paramref name="knownCurrencyIds"/> is null while the catalog is not loaded.
    /// </summary>
    public static bool NeedsCurrency(FinancialAlertDto alert, IReadOnlySet<int>? knownCurrencyIds = null) =>
        alert.AlertType.RequiresCurrency()
        && (alert.CurrencyId is null || (alert.CurrencyId is int id && knownCurrencyIds is not null && !knownCurrencyIds.Contains(id)));

    /// <summary>The comparison in words, as the form and the card write it: "Tell me when it is above".</summary>
    public static string ComparisonWords(AlertComparisonOperator comparison) => comparison switch
    {
        AlertComparisonOperator.GreaterThan => "above",
        AlertComparisonOperator.GreaterThanOrEqual => "at least",
        AlertComparisonOperator.LessThan => "below",
        AlertComparisonOperator.LessThanOrEqual => "at most",
        AlertComparisonOperator.Equal => "exactly",
        AlertComparisonOperator.NotEqual => "anything but",
        _ => comparison.ToString()
    };

    /// <summary>A balance is the one of today and a price change the one of the last payment, so a period says nothing there.</summary>
    public static bool HasPeriod(AlertType type) => type is not (AlertType.AccountBalance or AlertType.SubscriptionPriceChange);

    /// <summary>What the alert watches: the icon of its label, or one fixed icon for the other kinds.</summary>
    public static string IconOf(FinancialAlertDto alert) => alert.AlertType switch
    {
        AlertType.AccountBalance => Icons.Material.Outlined.AccountBalanceWallet,
        AlertType.CategorySpending => TransactionRowPresentation.IconFor(alert.LabelName),
        AlertType.MerchantSpending => Icons.Material.Outlined.Storefront,
        AlertType.LargeTransaction => Icons.Material.Outlined.Payments,
        AlertType.SubscriptionPriceChange => Icons.Material.Outlined.Subscriptions,
        _ => Icons.Material.Outlined.Notifications
    };

    /// <summary>The whole condition on one line, e.g. "Dining > 320.00 PLN".</summary>
    public static string RuleLabel(FinancialAlertDto alert, string? currencyCode)
    {
        var subject = alert.AlertType switch
        {
            AlertType.CategorySpending => !string.IsNullOrWhiteSpace(alert.LabelName) ? alert.LabelName : alert.LabelId is null ? "All labels" : "One label",
            AlertType.MerchantSpending => string.IsNullOrWhiteSpace(alert.MerchantName) ? "All merchants" : alert.MerchantName,
            AlertType.LargeTransaction => "One purchase",
            _ => TypeLabel(alert.AlertType)
        };
        return $"{subject} {ComparisonLabel(alert.ComparisonOperator)} {MoneyFormatter.Format(alert.Threshold, currencyCode)}";
    }

    /// <summary>
    /// The latest result, or null when there is none for the alert as it is now: one that was off when the alerts were last checked
    /// has not been checked.
    /// </summary>
    public static AlertEvaluationOutcome? LatestOutcome(FinancialAlertDto alert, AlertEvaluationOutcome? outcome) =>
        alert.IsEnabled && outcome?.Status != AlertTriggerStatus.Disabled ? outcome : null;

    /// <summary>The value the alert compares, or null when it was not checked. "None" when nothing matches the condition.</summary>
    public static string? ValueLabel(FinancialAlertDto alert, AlertEvaluationOutcome? outcome, string? currencyCode)
    {
        if (LatestOutcome(alert, outcome) is not AlertEvaluationOutcome latest || latest.Status == AlertTriggerStatus.Error) return null;

        return alert.AlertType switch
        {
            AlertType.LargeTransaction or AlertType.SubscriptionPriceChange when !latest.IsTriggered => "None",
            AlertType.SubscriptionPriceChange => MoneyFormatter.FormatSigned(latest.CurrentValue),
            _ => MoneyFormatter.Format(latest.CurrentValue, currencyCode)
        };
    }

    public static string StatusLabel(FinancialAlertDto alert, AlertEvaluationOutcome? outcome, IReadOnlySet<int>? knownCurrencyIds, bool isChecking)
    {
        if (!alert.IsEnabled) return NeedsCurrency(alert, knownCurrencyIds) ? "Choose currency" : "Off";

        return LatestOutcome(alert, outcome) switch
        {
            null => isChecking ? "Checking…" : "Not checked",
            { Status: AlertTriggerStatus.Error } => "Couldn’t check",
            { IsTriggered: true } => "Triggered",
            _ => "OK"
        };
    }
}