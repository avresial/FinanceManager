using MudBlazor;

namespace FinanceManager.Components.Shared.Layout;

public static class NavDestinations
{
    public static readonly NavDestination Dashboard = new("Dashboard", Icons.Material.Filled.Dashboard, "", "nav-dashboard");
    public static readonly NavDestination Transactions = new("Transactions", Icons.Material.Filled.ReceiptLong, "Transactions", "nav-transactions");
    public static readonly NavDestination Subscriptions = new("Subscriptions", Icons.Material.Filled.CalendarToday, "Subscriptions", "nav-subscriptions");
    public static readonly NavDestination Forecast = new("Forecast", Icons.Material.Filled.Timeline, "CashFlowForecast", "nav-cash-flow-forecast");
    public static readonly NavDestination Assets = new("Assets", Icons.Material.Filled.PieChart, "Assets", "nav-assets");
    public static readonly NavDestination Liabilities = new("Liabilities", Icons.Material.Filled.CreditCard, "Liabilities", "nav-liabilities");
    public static readonly NavDestination Alerts = new("Alerts", Icons.Material.Filled.Notifications, "Alerts", "nav-alerts");
    public static readonly NavDestination Automation = new("Automation", Icons.Material.Filled.AutoFixHigh, "TransactionRules", "nav-transaction-rules");
    public static readonly NavDestination Settings = new("Settings", Icons.Material.Filled.Settings, "UserSettings", "nav-settings");

    /// <summary>The menu below Dashboard, in order.</summary>
    public static readonly IReadOnlyList<(string Title, IReadOnlyList<NavDestination> Items)> Groups =
    [
        ("Money", [Transactions, Subscriptions, Forecast]),
        ("Wealth", [Assets, Liabilities]),
        ("Tools", [Alerts, Automation]),
    ];

    /// <summary>The pages with their own place in the bottom bar.</summary>
    public static readonly IReadOnlyList<NavDestination> BottomBar = [Dashboard with { Title = "Home" }, Transactions, Subscriptions, Assets];

    /// <summary>The pages a phone reaches only through More.</summary>
    public static readonly IReadOnlyList<NavDestination> OnlyInMenu = [Forecast, Liabilities, Alerts, Automation, Settings];
}