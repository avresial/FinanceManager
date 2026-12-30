namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Moves saved card choices from cards that no longer exist to the card that replaced them.</summary>
public static class DashboardCardReplacements
{
    // Replaced card ids by the id of their replacement. #1383
    private static readonly Dictionary<string, string[]> _replacedIds = new()
    {
        [DashboardCards.WorthALook] = ["insights", "financial-alerts"],
        ["investment-earnings"] = ["portfolio-return"],
    };

    /// <summary>
    /// Puts each replacement once in the place of the first card it replaces, with the first width chosen for one of
    /// them. It is hidden only when every card it replaces was hidden.
    /// </summary>
    public static void Apply(DashboardCardVisibilitySnapshot snapshot)
    {
        foreach (var (newId, oldIds) in _replacedIds)
        {
            var oldIdsInOrder = snapshot.CardOrder.Where(oldIds.Contains).Union(oldIds).ToList();
            snapshot.CardOrder = [.. snapshot.CardOrder.Select(id => oldIds.Contains(id) ? newId : id).Distinct()];

            if (oldIds.All(snapshot.HiddenCardIds.Contains))
                snapshot.HiddenCardIds.Add(newId);
            snapshot.HiddenCardIds.RemoveAll(oldIds.Contains);

            foreach (var oldId in oldIdsInOrder)
            {
                if (snapshot.CardWidths.Remove(oldId, out var width))
                    snapshot.CardWidths.TryAdd(newId, width);
            }
        }
    }
}