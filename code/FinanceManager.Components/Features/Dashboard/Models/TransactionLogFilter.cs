using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// Kind, currency, direction and label filters of the Transactions page; an empty list means "no restriction" for that
/// dimension, and a null <paramref name="Direction"/> lists both directions. An entry passes the label filter when it
/// carries any of the <see cref="Labels"/> (names, compared case-insensitively).
/// </summary>
public sealed record TransactionLogFilter(IReadOnlyList<TransactionKind> Kinds, IReadOnlyList<string> Currencies,
    TransactionFlow? Direction = null)
{
    public static readonly TransactionLogFilter None = new([], []);

    public IReadOnlyList<string> Labels { get; init; } = [];

    public bool IsActive => Kinds.Count != 0 || Currencies.Count != 0 || Direction is not null || Labels.Count != 0;
}