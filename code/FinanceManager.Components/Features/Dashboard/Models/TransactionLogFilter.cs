using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// Kind, currency and direction filters of the Transactions page; an empty list means "no restriction" for that
/// dimension, and a null <paramref name="Direction"/> lists both directions.
/// </summary>
public sealed record TransactionLogFilter(IReadOnlyList<TransactionKind> Kinds, IReadOnlyList<string> Currencies,
    TransactionFlow? Direction = null)
{
    public static readonly TransactionLogFilter None = new([], []);

    public bool IsActive => Kinds.Count != 0 || Currencies.Count != 0 || Direction is not null;
}