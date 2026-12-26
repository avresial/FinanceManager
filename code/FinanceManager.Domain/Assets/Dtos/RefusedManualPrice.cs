namespace FinanceManager.Domain.Assets.Dtos;

/// <param name="Row">Position of the refused row in the request, starting at 0.</param>
public record RefusedManualPrice(int Row, long ListingId, DateOnly Day, ManualPriceRefusal Reason, string Message);