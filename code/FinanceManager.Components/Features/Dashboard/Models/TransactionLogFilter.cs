using FinanceManager.Domain.Dashboard.Dtos;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// Kind, currency and label filters of the Transactions page; an empty list means "no restriction" for that dimension.
/// An entry passes the label filter when it carries any of the <see cref="Labels"/> (names, compared case-insensitively).
/// </summary>
public sealed record TransactionLogFilter(IReadOnlyList<TransactionKind> Kinds, IReadOnlyList<string> Currencies)
{
    public static readonly TransactionLogFilter None = new([], []);

    public IReadOnlyList<string> Labels { get; init; } = [];

    public bool IsActive => Kinds.Count != 0 || Currencies.Count != 0 || Labels.Count != 0;
}