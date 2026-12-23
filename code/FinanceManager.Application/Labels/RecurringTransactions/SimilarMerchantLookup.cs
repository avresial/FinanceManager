namespace FinanceManager.Application.Labels.RecurringTransactions;

/// <summary>Finds everything added for the same merchant without going through all other merchants.</summary>
internal sealed class SimilarMerchantLookup<T>(SimilarMerchants merchants)
{
    private readonly Dictionary<string, List<T>> _itemsByKey = [];

    public void Add(string merchant, T item)
    {
        foreach (var key in merchants.KeysSimilarTo(merchant))
        {
            if (!_itemsByKey.TryGetValue(key, out var items)) _itemsByKey.Add(key, items = []);
            items.Add(item);
        }
    }

    /// <summary>The items of the same merchant, in the order they were added.</summary>
    public IReadOnlyList<T> Find(string merchant) => _itemsByKey.GetValueOrDefault(merchants.KeyOf(merchant)) ?? [];
}