namespace FinanceManager.Domain.Dashboard.Dtos;

/// <summary>
/// The net change of one kind of transaction over a filtered range: cash per currency, bonds in units (<see cref="Currency"/> is null),
/// and trades by their cash impact per trade currency. Nothing is converted between currencies.
/// </summary>
public record TransactionRangeChange(TransactionKind Kind, string? Currency, decimal Net, int Count);