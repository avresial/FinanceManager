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

    /// <summary>
    /// The stored subscription of a series that changed its price: the one saved at the oldest of its prices. A row whose id was
    /// made for an older price already followed the change once, so it goes before a row that was saved for a later price.
    /// </summary>
    /// <param name="others">The other detected series, which keep the rows closer to their own amount.</param>
    /// <param name="idFor">The id a new subscription of the merchant gets at an amount.</param>
    public static SavedSubscription? FindForChangedPrice(
        RecurringPattern pattern,
        IEnumerable<SavedSubscription> saved,
        IReadOnlyCollection<RecurringPattern> others,
        Func<decimal, Guid> idFor)
    {
        List<decimal> prices = [.. pattern.PreviousReferenceAmounts, pattern.ReferenceAmount];
        var ids = prices.Select(idFor).ToList();
        return saved
            .Where(x => MerchantSimilarity.IsSameMerchant(x.MerchantKey, pattern.MerchantKey))
            .Select(x => (Saved: x, OldestById: ids.IndexOf(x.Row.Id), OldestByAmount: x.OldestPriceOf(prices, others)))
            .Where(x => x.OldestByAmount >= 0)
            .OrderBy(x => x.OldestById >= 0 ? Math.Min(x.OldestById, x.OldestByAmount) : x.OldestByAmount)
            .ThenBy(x => x.OldestById < 0)
            .ThenByDescending(x => MerchantSimilarity.Calculate(x.Saved.MerchantKey, pattern.MerchantKey))
            .ThenBy(x => x.Saved.Currency is null)
            .Select(x => x.Saved)
            .FirstOrDefault();
    }

    /// <summary>
    /// The stored subscription this series got its id from, though its amount moved on: it had followed a charge that turned out
    /// to be a one-off purchase. Rows that fit another series by amount are left to it.
    /// </summary>
    public static SavedSubscription? FindByOriginalId(
        RecurringPattern pattern,
        IEnumerable<SavedSubscription> saved,
        IReadOnlyCollection<RecurringPattern> others,
        Func<decimal, Guid> idFor)
    {
        var ids = pattern.PreviousReferenceAmounts.Append(pattern.ReferenceAmount).Select(idFor).ToHashSet();
        return saved.FirstOrDefault(x => ids.Contains(x.Row.Id)
            && x.ReferenceAmount is decimal amount
            && !others.Any(other => MerchantSimilarity.IsSameMerchant(x.MerchantKey, other.MerchantKey)
                && other.PreviousReferenceAmounts.Append(other.ReferenceAmount).Any(price => RecurringAmounts.AreSimilar(amount, price))));
    }

    /// <summary>True for a row saved after a price change split the series, at a price the series has since had.</summary>
    public bool IsSavedForLaterPrice(RecurringPattern pattern, IReadOnlyCollection<RecurringPattern> others) =>
        MerchantSimilarity.IsSameMerchant(MerchantKey, pattern.MerchantKey)
        && OldestPriceOf([.. pattern.PreviousReferenceAmounts, pattern.ReferenceAmount], others) > 0;

    // -1 when the saved amount is none of the prices, or is closer to the amount of another series.
    private int OldestPriceOf(List<decimal> prices, IReadOnlyCollection<RecurringPattern> others)
    {
        if (ReferenceAmount is not decimal amount) return -1;

        return prices.FindIndex(price => RecurringAmounts.AreSimilar(amount, price)
            && !others.Any(other => MerchantSimilarity.IsSameMerchant(MerchantKey, other.MerchantKey)
                && RecurringAmounts.AreSimilar(amount, other.ReferenceAmount)
                && Math.Abs(amount - other.ReferenceAmount) < Math.Abs(amount - price)));
    }
}