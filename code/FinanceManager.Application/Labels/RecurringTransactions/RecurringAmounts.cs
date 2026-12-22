namespace FinanceManager.Application.Labels.RecurringTransactions;

internal static class RecurringAmounts
{
    private const decimal _tolerance = 0.05m;

    /// <summary>True when <paramref name="candidateAmount"/> is within 5% of <paramref name="referenceAmount"/>.</summary>
    public static bool AreSimilar(decimal referenceAmount, decimal candidateAmount) =>
        Math.Abs(candidateAmount - referenceAmount) <= referenceAmount * _tolerance;

    /// <summary>
    /// True when at least half of the consecutive amounts are identical: a fixed price, possibly with a
    /// few price changes, as opposed to an amount that differs every time.
    /// </summary>
    public static bool AreSteady(IReadOnlyList<decimal> amounts) =>
        amounts.Zip(amounts.Skip(1)).Count(pair => pair.First == pair.Second) * 2 >= amounts.Count - 1;

    public static decimal Median(IEnumerable<decimal> values)
    {
        var ordered = values.Order().ToList();
        var middle = ordered.Count / 2;
        return ordered.Count % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2m
            : ordered[middle];
    }
}