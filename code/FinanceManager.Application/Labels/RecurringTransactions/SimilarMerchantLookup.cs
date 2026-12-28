namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Finds everything added for the same merchant without going through all other merchants.</summary>
internal sealed class SimilarMerchantLookup<T>(SimilarMerchants merchants)
{
    private readonly Dictionary<string, List<T>> _itemsByKey = [];

    public void Add(string merchant, T item)
    {
        foreach (var key in merchants.KeysSimilarTo(merchant))
            AddToKey(key, item);
    }

    /// <summary>Stores an item once, for callers that do not need insertion order across keys.</summary>
    public void AddByExactKey(string merchant, T item) => AddToKey(merchants.KeyOf(merchant), item);

    /// <summary>Finds buckets populated with <see cref="AddByExactKey"/>. The bucket order is unspecified.</summary>
    public IEnumerable<IReadOnlyList<T>> FindSimilarBuckets(string merchant)
    {
        foreach (var key in merchants.KeysSimilarTo(merchant))
        {
            if (_itemsByKey.TryGetValue(key, out var items))
                yield return items;
        }
    }

    private void AddToKey(string key, T item)
    {
        if (!_itemsByKey.TryGetValue(key, out var items)) _itemsByKey.Add(key, items = []);
        items.Add(item);
    }

    /// <summary>The items of the same merchant, in the order they were added.</summary>
    public IReadOnlyList<T> Find(string merchant) => _itemsByKey.GetValueOrDefault(merchants.KeyOf(merchant)) ?? [];
}