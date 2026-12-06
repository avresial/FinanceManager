namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// The summed change and entry count of one currency over a filtered range; <see cref="Currency"/> is null when the code is unknown.
/// <see cref="UnpricedCount"/> counts entries in the group whose unit price is missing (<c>&lt;= 0</c>), used by trades.
/// </summary>
public record OwnerRangeTotal(string? Currency, decimal Net, int Count, int UnpricedCount = 0);