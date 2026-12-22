namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Combines a page's default card order with the order its user saved.</summary>
public static class DashboardCardOrder
{
    /// <summary>
    /// Returns every id of <paramref name="defaultIds"/> in the saved order. Saved ids the page no longer
    /// has are dropped. A card the saved order does not know, such as one added in a later release, goes
    /// right after the card it follows by default.
    /// </summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> defaultIds, IReadOnlyList<string> savedIds)
    {
        var order = savedIds.Where(defaultIds.Contains).Distinct().ToList();
        for (var i = 0; i < defaultIds.Count; i++)
        {
            // The previous default card is always in the order by now, so its position is known.
            if (!order.Contains(defaultIds[i]))
                order.Insert(i == 0 ? 0 : order.IndexOf(defaultIds[i - 1]) + 1, defaultIds[i]);
        }

        return order;
    }

    /// <summary>
    /// Moves <paramref name="cardId"/> to the place of <paramref name="targetId"/>: before it when moving
    /// towards the start, after it when moving towards the end. An unknown id leaves the order as it is.
    /// </summary>
    public static IReadOnlyList<string> Move(IReadOnlyList<string> order, string cardId, string targetId)
    {
        var moved = order.ToList();
        var target = moved.IndexOf(targetId);
        if (target < 0 || !moved.Remove(cardId))
            return order;

        moved.Insert(target, cardId);
        return moved;
    }
}