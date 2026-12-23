using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>A stored subscription as it was read, so updating the row while matching cannot change what later series match.</summary>
internal sealed record SavedSubscription(RecurringSubscription Row, string MerchantKey, string? Currency, decimal? ReferenceAmount)
{
    public static SavedSubscription From(RecurringSubscription row) =>
        new(row, row.MerchantKey, row.Currency, row.ReferenceAmount);

    /// <summary>
    /// The stored subscription this series belongs to: a similar merchant with an amount within tolerance, closest first.
    /// </summary>
    /// <param name="allSeries">
    /// Every series, reported or not. A subscription saved without an amount belongs to a series only when its merchant
    /// has no other one that it could have been saved for.
    /// </param>
    public static SavedSubscription? FindFor(
        RecurringPattern pattern,
        IEnumerable<SavedSubscription> saved,
        Func<IReadOnlyList<RecurringPattern>> allSeries) =>
        saved
            .Select(x => (Saved: x, Similarity: MerchantSimilarity.Calculate(x.MerchantKey, pattern.MerchantKey)))
            .Where(x => x.Similarity >= MerchantSimilarity.Threshold)
            .Where(x => x.Saved.ReferenceAmount is decimal referenceAmount
                ? RecurringAmounts.AreSimilar(referenceAmount, pattern.ReferenceAmount)
                : allSeries().Count(candidate => MerchantSimilarity.IsSameMerchant(x.Saved.MerchantKey, candidate.MerchantKey)) == 1)
            .OrderByDescending(x => x.Similarity)
            .ThenBy(x => x.Saved.ReferenceAmount is decimal referenceAmount
                ? Math.Abs(referenceAmount - pattern.ReferenceAmount)
                : decimal.MaxValue)
            .ThenBy(x => x.Saved.Currency is null)
            .Select(x => x.Saved)
            .FirstOrDefault();
}