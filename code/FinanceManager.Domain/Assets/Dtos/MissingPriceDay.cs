namespace FinanceManager.Domain.Assets.Dtos;

public sealed record MissingPriceDay(long ListingId, DateOnly Day, PriorListingPrice? LastPrice);