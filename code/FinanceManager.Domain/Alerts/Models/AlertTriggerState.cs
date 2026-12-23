using FinanceManager.Domain.Alerts.Enums;

namespace FinanceManager.Domain.Alerts.Models;

/// <summary>What an evaluation found stored with an alert. When it is no longer the same, something else saved the alert since.</summary>
public sealed record AlertTriggerState(AlertTriggerStatus Status, string? ConditionFingerprint, DateTime? UpdatedAt);