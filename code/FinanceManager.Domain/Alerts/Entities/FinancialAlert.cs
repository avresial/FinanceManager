using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Alerts.Models;

namespace FinanceManager.Domain.Alerts.Entities;

public class FinancialAlert
{
    public const int FingerprintMaxLength = 1000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public int UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public AlertType AlertType { get; set; }
    public bool IsEnabled { get; set; } = true;
    public AlertComparisonOperator ComparisonOperator { get; set; } = AlertComparisonOperator.GreaterThan;
    public decimal Threshold { get; set; }
    public AlertEvaluationPeriod EvaluationPeriod { get; set; } = AlertEvaluationPeriod.CurrentMonth;

    public int? CurrencyId { get; set; }
    public int? LabelId { get; set; }
    public string? LabelName { get; set; }
    public string? MerchantName { get; set; }
    public Guid? SubscriptionId { get; set; }

    public AlertTriggerStatus LastStatus { get; set; } = AlertTriggerStatus.Healthy;
    public DateTime? LastTriggeredAt { get; set; }
    public decimal? LastTriggeredValue { get; set; }

    /// <summary>
    /// The condition that triggered last; null once it ended. A <see cref="AlertType.SubscriptionPriceChange"/> alert keeps here
    /// which payments it has already checked, also while nothing is triggered.
    /// </summary>
    public string? LastTriggeredConditionFingerprint { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    // Parameterless constructor for persistence and serialization frameworks.
    public FinancialAlert()
    {
    }

    public FinancialAlert(
        int userId,
        string title,
        AlertType alertType,
        AlertComparisonOperator comparisonOperator,
        decimal threshold,
        AlertEvaluationPeriod evaluationPeriod = AlertEvaluationPeriod.CurrentMonth,
        int? currencyId = null,
        int? labelId = null,
        string? labelName = null,
        string? merchantName = null,
        Guid? subscriptionId = null)
    {
        UserId = userId;
        Title = title;
        AlertType = alertType;
        ComparisonOperator = comparisonOperator;
        Threshold = threshold;
        EvaluationPeriod = evaluationPeriod;
        CurrencyId = currencyId;
        LabelId = labelId;
        LabelName = labelName;
        MerchantName = merchantName;
        SubscriptionId = subscriptionId;
    }

    public static FinancialAlert FromCommand(int userId, CreateFinancialAlert command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return new FinancialAlert(
            userId,
            command.Title,
            command.AlertType,
            command.ComparisonOperator,
            command.Threshold,
            command.EvaluationPeriod,
            command.CurrencyId,
            command.LabelId,
            command.LabelName,
            command.MerchantName,
            command.SubscriptionId);
    }

    public void UpdateFrom(UpdateFinancialAlert command)
    {
        // Threshold and operator only change how a price change is judged, so what was checked stays valid for them.
        if (command.AlertType != AlertType || command.IsEnabled != IsEnabled || command.SubscriptionId != SubscriptionId)
            ForgetCheckedPayments(command.AlertType);

        Title = command.Title;
        IsEnabled = command.IsEnabled;
        ComparisonOperator = command.ComparisonOperator;
        Threshold = command.Threshold;
        EvaluationPeriod = command.EvaluationPeriod;
        CurrencyId = command.CurrencyId;
        LabelId = command.LabelId;
        LabelName = command.LabelName;
        MerchantName = command.MerchantName;
        SubscriptionId = command.SubscriptionId;
        AlertType = command.AlertType;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetEnabled(bool isEnabled, DateTime updatedAt)
    {
        if (isEnabled != IsEnabled) ForgetCheckedPayments(AlertType);
        IsEnabled = isEnabled;
        UpdatedAt = updatedAt;
    }

    public AlertTriggerState GetTriggerState() => new(LastStatus, LastTriggeredConditionFingerprint, UpdatedAt);

    public void RecordTrigger(decimal observedValue, string conditionFingerprint, DateTime triggeredAt)
    {
        LastStatus = AlertTriggerStatus.Triggered;
        LastTriggeredValue = observedValue;
        LastTriggeredConditionFingerprint = conditionFingerprint;
        LastTriggeredAt = triggeredAt;
        UpdatedAt = triggeredAt;
    }

    /// <param name="conditionFingerprint">What an alert that remembers its checks keeps; null for every other alert.</param>
    public void RecordResolved(DateTime evaluatedAt, string? conditionFingerprint = null)
    {
        LastStatus = AlertTriggerStatus.Healthy;
        LastTriggeredConditionFingerprint = conditionFingerprint;
        UpdatedAt = evaluatedAt;
    }

    // A price alert that watches something else, or was off, starts like a new one: what it checked before says nothing about
    // the payments it did not look at.
    private void ForgetCheckedPayments(AlertType newType)
    {
        if (AlertType != AlertType.SubscriptionPriceChange && newType != AlertType.SubscriptionPriceChange) return;

        LastStatus = AlertTriggerStatus.Healthy;
        LastTriggeredConditionFingerprint = null;
    }

    public bool IsUnchangedTrigger(string conditionFingerprint)
    {
        return LastStatus == AlertTriggerStatus.Triggered
            && string.Equals(LastTriggeredConditionFingerprint, conditionFingerprint, StringComparison.Ordinal);
    }
}