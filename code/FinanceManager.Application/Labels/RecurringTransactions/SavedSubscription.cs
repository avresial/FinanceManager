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
    /// The stored subscription of a series that changed its price: a row at the current price keeps the series, otherwise the
    /// row at the latest earlier price follows the change.
    /// </summary>
    /// <param name="others">The other detected series, which keep the rows closer to their own amount.</param>
    /// <param name="idsFor">The ids a new subscription of the merchant can get at an amount.</param>
    public static SavedSubscription? FindForChangedPrice(
        RecurringPattern pattern,
        IEnumerable<SavedSubscription> saved,
        IReadOnlyCollection<RecurringPattern> others,
        Func<decimal, Guid[]> idsFor)
    {
        var rows = saved.Where(x => MerchantSimilarity.IsSameMerchant(x.MerchantKey, pattern.MerchantKey)).ToList();
        // A row that already followed this series has the id of an older price, which tells it from one saved at the same amount.
        var olderIds = pattern.PreviousReferenceAmounts.SelectMany(idsFor).ToHashSet();

        IEnumerable<SavedSubscription> At(decimal price) => rows
            .Where(x => x.IsAtPrice(price, others))
            .OrderByDescending(x => MerchantSimilarity.Calculate(x.MerchantKey, pattern.MerchantKey))
            .ThenBy(x => Math.Abs(x.ReferenceAmount!.Value - price))
            .ThenBy(x => x.Currency is null);

        var atCurrentPrice = At(pattern.ReferenceAmount).OrderBy(x => !olderIds.Contains(x.Row.Id)).ToList();
        var atEarlierPrice = pattern.PreviousReferenceAmounts.Reverse().SelectMany(At).FirstOrDefault(x => !atCurrentPrice.Contains(x));
        // An ended plan's row keeps the series only when there is no other row it could belong to.
        return atCurrentPrice.FirstOrDefault(x => olderIds.Contains(x.Row.Id) || !x.BelongsToEndedPlan(pattern, idsFor))
            ?? atEarlierPrice
            ?? atCurrentPrice.FirstOrDefault();
    }

    /// <summary>
    /// True for a row of another, ended plan that happens to have the new price of a series. Its id shows it was made at that
    /// price, which takes more charges than the series has had there so far, so it was not made for this series.
    /// </summary>
    private bool BelongsToEndedPlan(RecurringPattern pattern, Func<decimal, Guid[]> idsFor) =>
        pattern.CurrentPriceCharges < RecurringCadenceRules.MinimumOccurrences(pattern.Result.Cadence)
        && (idsFor(pattern.ReferenceAmount).Contains(Row.Id)
            || (ReferenceAmount is decimal amount && idsFor(amount).Contains(Row.Id)));

    /// <summary>
    /// The stored subscription this series got its id from, though its amount moved on: it had followed a charge that turned out
    /// to be a one-off purchase. Rows that fit another series by amount are left to it.
    /// </summary>
    public static SavedSubscription? FindByOriginalId(
        RecurringPattern pattern,
        IEnumerable<SavedSubscription> saved,
        IReadOnlyCollection<RecurringPattern> others,
        Func<decimal, Guid[]> idsFor)
    {
        var ids = pattern.PreviousReferenceAmounts.Append(pattern.ReferenceAmount).SelectMany(idsFor).ToHashSet();
        return saved.FirstOrDefault(x => ids.Contains(x.Row.Id)
            && x.ReferenceAmount is decimal amount
            && !others.Any(other => MerchantSimilarity.IsSameMerchant(x.MerchantKey, other.MerchantKey)
                && other.PreviousReferenceAmounts.Append(other.ReferenceAmount).Any(price => RecurringAmounts.AreSimilar(amount, price))));
    }

    // False when the amount is closer to that of another series.
    private bool IsAtPrice(decimal price, IReadOnlyCollection<RecurringPattern> others) =>
        ReferenceAmount is decimal amount
        && RecurringAmounts.AreSimilar(amount, price)
        && !others.Any(other => MerchantSimilarity.IsSameMerchant(MerchantKey, other.MerchantKey)
            && RecurringAmounts.AreSimilar(amount, other.ReferenceAmount)
            && Math.Abs(amount - other.ReferenceAmount) < Math.Abs(amount - price));
}