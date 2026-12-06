namespace FinanceManager.Domain.Dashboard.Dtos;

/// <summary>
/// One entry of the Top movers card in its native amount: cash and dividends in their currency, trades by cash impact in the trade
/// currency, bonds in units (<see cref="Currency"/> is null). <see cref="Title"/> and <see cref="Detail"/> are raw captions the UI completes.
/// </summary>
public record TransactionMover(TransactionKind Kind, long EntryId, DateTime Date, string? Title, string? Detail, decimal Amount, string? Currency);