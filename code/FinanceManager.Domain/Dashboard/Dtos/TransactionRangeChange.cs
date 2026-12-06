namespace FinanceManager.Domain.Dashboard.Dtos;

/// <summary>
/// The net change of one kind of transaction over a filtered range: cash per currency, bonds in units (<see cref="Currency"/> is null),
/// and trades by their cash impact per trade currency. Nothing is converted between currencies.
/// <see cref="UnpricedCount"/> counts trades in the line with no stored unit price (<c>&lt;= 0</c>).
/// </summary>
public record TransactionRangeChange(TransactionKind Kind, string? Currency, decimal Net, int Count, int UnpricedCount = 0);