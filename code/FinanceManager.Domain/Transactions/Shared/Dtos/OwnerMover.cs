namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// One ranking candidate for the Top movers card. <see cref="Amount"/> is what the card shows (units for bonds, money otherwise);
/// <see cref="Value"/> is the money value it ranks by, in <see cref="Currency"/>: the amount itself, or units times the bond's unit value.
/// <see cref="Title"/> and <see cref="Detail"/> are raw captions (a description, bond name or ticker; a first label or trade type) the UI completes.
/// </summary>
public record OwnerMover(long EntryId, DateTime Date, string? Currency, decimal Amount, decimal Value, string? Title, string? Detail);