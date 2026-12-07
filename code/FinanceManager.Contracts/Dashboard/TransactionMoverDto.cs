namespace FinanceManager.Contracts.Dashboard;

/// <summary>
/// One Top movers entry in its native amount; <see cref="Currency"/> is null for bonds, which count units. <see cref="Title"/> is a
/// description, bond name, ticker or holding name; <see cref="Detail"/> is the first label, or Buy/Sell for trades.
/// </summary>
public record TransactionMoverDto(TransactionKindDto Kind, long EntryId, DateTime Date, string? Title, string? Detail, decimal Amount, string? Currency);