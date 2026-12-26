namespace FinanceManager.Application.Labels.Changes;

/// <param name="TakenName">The stored name that stands in the way, for <see cref="LabelChangeOutcome.NameTaken"/>.</param>
public sealed record LabelChangeResult(LabelChangeOutcome Outcome, string? TakenName = null);