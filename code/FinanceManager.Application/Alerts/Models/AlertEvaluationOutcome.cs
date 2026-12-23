using FinanceManager.Domain.Alerts.Enums;
using System.Text.Json.Serialization;

namespace FinanceManager.Application.Alerts.Models;

public record AlertEvaluationOutcome(
    Guid AlertId,
    string AlertTitle,
    AlertType AlertType,
    AlertTriggerStatus Status,
    bool IsTriggered,
    DateTime? TriggeredAt,
    bool IsSuppressed,
    DeDuplicationReason DeDuplicationReason,
    decimal CurrentValue,
    decimal Threshold,
    AlertComparisonOperator ComparisonOperator,
    string ConditionFingerprint,
    string Message,
    DateTime EvaluatedAt,
    IReadOnlyDictionary<string, string> Context,
    string? ErrorMessage = null,
    IReadOnlyList<AlertTransactionReference>? MatchingTransactions = null,
    int MatchingTransactionCount = 0,
    int OccurrenceCount = 0)
{
    /// <summary>True when the fingerprint is what the alert has checked, to be stored whether or not it triggered.</summary>
    [JsonIgnore]
    public bool KeepsFingerprint { get; init; }
}