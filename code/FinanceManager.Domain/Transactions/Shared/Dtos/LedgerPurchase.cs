namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>
/// One purchase in an owner's ledger partition, dated <see cref="Date"/> and measured in <see cref="Units"/>.
/// <see cref="Previous"/> links to the next older purchase, forming a chain that runs newest first.
/// </summary>
public sealed record LedgerPurchase(DateOnly Date, decimal Units, LedgerPurchase? Previous = null);