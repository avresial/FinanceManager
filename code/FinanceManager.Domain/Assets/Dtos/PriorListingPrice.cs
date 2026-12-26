namespace FinanceManager.Domain.Assets.Dtos;

public sealed record PriorListingPrice(DateOnly Day, decimal Price, string Currency);