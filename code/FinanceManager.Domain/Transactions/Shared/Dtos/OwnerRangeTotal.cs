namespace FinanceManager.Domain.Transactions.Shared.Dtos;

/// <summary>The summed change and the number of entries of one currency over a filtered range; <see cref="Currency"/> is null when the code is unknown.</summary>
public record OwnerRangeTotal(string? Currency, decimal Net, int Count);