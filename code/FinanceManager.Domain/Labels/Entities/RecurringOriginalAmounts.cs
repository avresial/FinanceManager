namespace FinanceManager.Domain.Labels.Entities;

/// <summary>What a recurring series costs in the currency it is charged in, kept when its amounts were converted.</summary>
public sealed record RecurringOriginalAmounts(string Currency, decimal LastAmount, decimal PreviousAmount)
{
    public decimal PriceDelta => LastAmount - PreviousAmount;
}
