using MudBlazor;

namespace FinanceManager.Components.Shared.Helpers;

/// <summary>Picks the icon that stands in for a transaction label.</summary>
public static class TransactionRowPresentation
{
    // Ordered: first matching keyword wins. Labels are free text, so a keyword matches the start of a
    // word ("grocer" matches "Groceries", but "fee" does not match "Coffee"); anything unknown gets a
    // neutral receipt.
    private static readonly (string[] Keywords, string Icon)[] _labelIcons =
    [
        (["salary", "wage", "payroll", "paycheck", "income"], Icons.Material.Outlined.Payments),
        (["restaurant", "cafe", "coffee", "dining"], Icons.Material.Outlined.Restaurant),
        (["grocer", "food", "supermarket"], Icons.Material.Outlined.ShoppingCart),
        (["loan", "credit"], Icons.Material.Outlined.AccountBalance),
        (["rent", "mortgage", "housing", "home"], Icons.Material.Outlined.Home),
        (["invest", "stock", "bond", "etf", "broker", "saving"], Icons.Material.Outlined.TrendingUp),
        (["travel", "flight", "holiday", "hotel"], Icons.Material.Outlined.Flight),
        (["fuel", "car", "taxi"], Icons.Material.Outlined.DirectionsCar),
        (["transport", "train", "tram"], Icons.Material.Outlined.Train),
        (["utilit", "electric", "water", "gas", "internet", "phone"], Icons.Material.Outlined.Bolt),
        (["subscription", "netflix", "spotify", "streaming"], Icons.Material.Outlined.Subscriptions),
        (["health", "pharmacy", "doctor", "medical"], Icons.Material.Outlined.LocalHospital),
        (["education", "school", "course"], Icons.Material.Outlined.School),
        (["entertain", "cinema", "concert"], Icons.Material.Outlined.LocalActivity),
        (["transfer"], Icons.Material.Outlined.SwapHoriz),
        (["tax", "insurance", "fee"], Icons.Material.Outlined.Receipt)
    ];

    private static readonly char[] _wordSeparators = [' ', '-', '_', '/', '&', ',', '.', '(', ')'];

    public static string IconFor(string? labelName)
    {
        if (!string.IsNullOrWhiteSpace(labelName))
        {
            var words = labelName.Split(_wordSeparators, StringSplitOptions.RemoveEmptyEntries);
            foreach (var (keywords, icon) in _labelIcons)
            {
                if (keywords.Any(keyword => words.Any(word => word.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))))
                    return icon;
            }
        }

        return Icons.Material.Outlined.ReceiptLong;
    }
}