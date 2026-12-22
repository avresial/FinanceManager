namespace FinanceManager.Domain.Labels.Entities;

/// <summary>One recorded charge of a recurring series. Several entries on the same day are one charge with their total.</summary>
public sealed record RecurringCharge(DateTime Date, decimal Amount);