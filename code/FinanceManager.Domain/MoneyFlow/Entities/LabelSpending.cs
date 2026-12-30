namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <summary>Positive spending in the display currency. A null id denotes unlabelled payments.</summary>
public sealed record LabelSpending(string Name, decimal Value, int? LabelId = null);