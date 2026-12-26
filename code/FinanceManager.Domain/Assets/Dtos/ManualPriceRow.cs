namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>One manual price, as quoted on the exchange in the listing's trading currency.</summary>
/// <param name="Currency">Refused when it is not the listing's trading currency. Leave it out to accept that currency.</param>
public record ManualPriceRow(long ListingId, DateOnly Day, decimal Price, string? Currency = null);