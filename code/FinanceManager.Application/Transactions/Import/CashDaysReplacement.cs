using FinanceManager.Domain.Transactions.Import;

namespace FinanceManager.Application.Transactions.Import;

/// <summary>
/// What replacing reviewed cash days came to. <paramref name="OutdatedDays"/> holds the fresh comparison of every day whose saved
/// entries changed since the review; when there is one, nothing was saved.
/// </summary>
public sealed record CashDaysReplacement(bool Saved, IReadOnlyList<ImportConflict> OutdatedDays);