namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Finds everything added for the same merchant without going through all other merchants.</summary>
internal sealed class SimilarMerchantLookup<T>(SimilarMerchants merchants)
{
    private readonly Dictionary<string, List<T>> _orderedItems = [];
    private Dictionary<string, List<T>>? _exactItems;

    public void Add(string merchant, T item)
    {
        var neighbors = merchants.KeysSimilarTo(merchant);
        if (merchants.SharedBucketKey(neighbors) is string sharedKey)
        {
            AddToKey(_orderedItems, sharedKey, item);
            return;
        }

        foreach (var key in neighbors)
            AddToKey(_orderedItems, key, item);
    }

    /// <summary>Stores an item once, for callers that do not need insertion order across keys.</summary>
    public void AddByExactKey(string merchant, T item) => AddToKey(_exactItems ??= [], merchants.KeyOf(merchant), item);

    /// <summary>Finds buckets populated with <see cref="AddByExactKey"/>. The bucket order is unspecified.</summary>
    public IEnumerable<IReadOnlyList<T>> FindSimilarBuckets(string merchant)
    {
        foreach (var key in merchants.KeysSimilarTo(merchant))
        {
            if (_exactItems?.TryGetValue(key, out var items) == true)
                yield return items;
        }
    }

    private static void AddToKey(Dictionary<string, List<T>> buckets, string key, T item)
    {
        if (!buckets.TryGetValue(key, out var items)) buckets.Add(key, items = []);
        items.Add(item);
    }

    /// <summary>Finds items stored with <see cref="Add"/>, in the order they were added.</summary>
    public IReadOnlyList<T> Find(string merchant) => _orderedItems.GetValueOrDefault(merchants.OrderedBucketKeyOf(merchant)) ?? [];
}