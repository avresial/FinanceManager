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

    public int ActiveCount => Kinds.Count + Currencies.Count + Labels.Count + (Direction is null ? 0 : 1);

    public bool IsActive => ActiveCount != 0;
}