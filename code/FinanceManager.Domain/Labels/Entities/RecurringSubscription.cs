namespace FinanceManager.Domain.Labels.Entities;

public class RecurringSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int UserId { get; set; }
    public string MerchantKey { get; set; } = string.Empty;

    /// <summary>Code of the currency of the payments. Null until the first read of a row saved before currencies were told apart.</summary>
    public string? Currency { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal? ReferenceAmount { get; set; }
    public bool IsMuted { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsFlaggedForReview { get; set; }
}