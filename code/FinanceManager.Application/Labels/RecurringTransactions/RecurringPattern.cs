using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>A detected recurring series with the key and amount used to match it to a stored subscription.</summary>
/// <param name="HasEnoughEvidence">False for a series that repeats but is too weak to be reported.</param>
internal sealed record RecurringPattern(
    string MerchantKey,
    decimal ReferenceAmount,
    RecurringTransactionResult Result,
    bool HasEnoughEvidence)
{
    /// <summary>Reference amounts of the prices before the current one, oldest first; empty without a joined price change.</summary>
    public IReadOnlyList<decimal> PreviousReferenceAmounts { get; init; } = [];

    /// <summary>How many times the current price was charged.</summary>
    public int CurrentPriceCharges { get; init; }
}