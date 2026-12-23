using FinanceManager.Application.Alerts.Models;

namespace FinanceManager.Application.Alerts.Services.Conditions;

public sealed record AlertConditionResult(
    bool ConditionMet,
    decimal ObservedValue,
    string Fingerprint,
    string Message,
    IReadOnlyDictionary<string, string> Context,
    IReadOnlyList<AlertTransactionReference>? MatchingTransactions = null,
    int MatchingTransactionCount = 0,
    int? OccurrenceCount = null)
{
    /// <summary>
    /// Whether the condition should fire, for a condition that remembers in <see cref="Fingerprint"/> what it has checked, so the
    /// fingerprint is stored after every evaluation. Null for one that fires whenever its fingerprint changes.
    /// </summary>
    public bool? IsNew { get; init; }
}