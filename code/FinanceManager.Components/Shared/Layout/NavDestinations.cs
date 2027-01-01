using MudBlazor;

namespace FinanceManager.Components.Shared.Layout;

public static class NavDestinations
{
    public static readonly NavDestination Dashboard = new("Dashboard", Icons.Material.Outlined.Dashboard, Icons.Material.Filled.Dashboard, "", "nav-dashboard");
    public static readonly NavDestination Transactions = new("Transactions", Icons.Material.Outlined.ReceiptLong, Icons.Material.Filled.ReceiptLong, "Transactions", "nav-transactions");
    public static readonly NavDestination Subscriptions = new("Subscriptions", Icons.Material.Outlined.CalendarToday, Icons.Material.Filled.CalendarToday, "Subscriptions", "nav-subscriptions");
    public static readonly NavDestination Forecast = new("Forecast", Icons.Material.Outlined.Timeline, Icons.Material.Filled.Timeline, "CashFlowForecast", "nav-cash-flow-forecast");
    public static readonly NavDestination Assets = new("Assets", Icons.Material.Outlined.PieChart, Icons.Material.Filled.PieChart, "Assets", "nav-assets");
    public static readonly NavDestination Liabilities = new("Liabilities", Icons.Material.Outlined.CreditCard, Icons.Material.Filled.CreditCard, "Liabilities", "nav-liabilities");
    public static readonly NavDestination Alerts = new("Alerts", Icons.Material.Outlined.Notifications, Icons.Material.Filled.Notifications, "Alerts", "nav-alerts");
    public static readonly NavDestination Automation = new("Automation", Icons.Material.Outlined.AutoFixHigh, Icons.Material.Filled.AutoFixHigh, "TransactionRules", "nav-transaction-rules");
    public static readonly NavDestination Settings = new("Settings", Icons.Material.Outlined.Settings, Icons.Material.Filled.Settings, "UserSettings", "nav-settings");
}