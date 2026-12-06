namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// The net change of one kind of transaction over a filtered range; <see cref="Currency"/> is null for bonds, which count units.
/// <see cref="UnpricedCount"/> counts trades in the line with no stored unit price (<c>&lt;= 0</c>).
/// </summary>
public record TransactionRangeChangeDto(TransactionKindDto Kind, string? Currency, decimal Net, int Count, int UnpricedCount = 0);