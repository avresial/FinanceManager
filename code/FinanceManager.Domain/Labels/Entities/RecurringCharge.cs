namespace FinanceManager.Domain.Labels.Entities;

/// <summary>One recorded charge of a recurring series. Several entries on the same day are one charge with their total.</summary>
/// <param name="Currency">Code of the currency <paramref name="Amount"/> is in. It stays the original one when the day has no exchange rate.</param>
/// <param name="OriginalAmount">The charge before conversion, in the currency of <see cref="RecurringTransactionResult.Original"/>; null when it was not converted.</param>
public sealed record RecurringCharge(DateTime Date, decimal Amount, string Currency, decimal? OriginalAmount = null);