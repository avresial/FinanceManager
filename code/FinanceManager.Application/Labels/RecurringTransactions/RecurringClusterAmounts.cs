namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>
/// The amounts of one growing cluster, kept in order, so that testing whether another one fits needs only the median, the
/// smallest and the largest of them.
/// </summary>
internal sealed class RecurringClusterAmounts
{
    private readonly List<decimal> _ordered = [];

    // Two similar amounts differ by less than these factors, so an amount further from the smallest or the largest never
    // fits. Rejects most candidates without looking any further.
    private const decimal _lowestShare = 0.9m;
    private const decimal _highestShare = 1.11m;
    private decimal _lowest;
    private decimal _highest;

    /// <summary>True when every amount, <paramref name="amount"/> included, is similar to the median of all of them.</summary>
    public bool Fits(decimal amount)
    {
        if (_ordered.Count > 0 && (amount < _lowest || amount > _highest)) return false;

        var at = IndexFor(amount);
        decimal With(int index) => index < at ? _ordered[index] : index == at ? amount : _ordered[index - 1];
        var count = _ordered.Count + 1;
        var middle = count / 2;
        var median = count % 2 == 0 ? (With(middle - 1) + With(middle)) / 2m : With(middle);

        // The smallest and the largest are the furthest from the median.
        return RecurringAmounts.AreSimilar(median, With(0)) && RecurringAmounts.AreSimilar(median, With(count - 1));
    }

    public void Add(decimal amount)
    {
        _ordered.Insert(IndexFor(amount), amount);
        _lowest = _ordered[^1] * _lowestShare;
        _highest = _ordered[0] * _highestShare;
    }

    private int IndexFor(decimal amount)
    {
        var index = _ordered.BinarySearch(amount);
        return index < 0 ? ~index : index;
    }
}