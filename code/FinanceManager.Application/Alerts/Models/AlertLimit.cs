using FinanceManager.Domain.Alerts.Enums;

namespace FinanceManager.Application.Alerts.Models;

/// <summary>Progress is measured in the original currency. Amounts are null when no display rate is available.</summary>
public sealed record AlertLimit(Guid Id, string Title, bool Passed, AlertComparisonOperator Comparison,
    decimal? Progress, decimal? Value, decimal? Threshold);