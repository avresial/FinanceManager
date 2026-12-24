using FinanceManager.Domain.Identity.Entities;
using MudBlazor;
using System.Security.Claims;

namespace FinanceManager.Components.Shared.Layout;

/// <summary>The links of one part of the app. The menu, the user menu and the bottom bar are the same everywhere and only show another area.</summary>
/// <param name="Dashboard">The first link of the menu.</param>
/// <param name="Groups">The menu below Dashboard, in order.</param>
/// <param name="BottomBar">The pages with their own place in the bottom bar.</param>
public sealed record NavArea(NavDestination Dashboard, IReadOnlyList<(string Title, IReadOnlyList<NavDestination> Items)> Groups, IReadOnlyList<NavDestination> BottomBar)
{
    private static readonly NavDestination _adminDashboard = new("Dashboard", Icons.Material.Filled.Dashboard, "Admin/Dashboard", "nav-admin-dashboard");
    private static readonly NavDestination _adminUsers = new("Users", Icons.Material.Filled.People, "Admin/Users", "nav-admin-users");
    private static readonly NavDestination _adminAssets = new("Assets", Icons.Material.Filled.Inventory, "Admin/Assets", "nav-admin-assets", "Admin/AddAsset", "Admin/EditAsset");
    private static readonly NavDestination _adminLogs = new("Logs", Icons.Material.Filled.ReportProblem, "Admin/Logs", "nav-admin-logs");

    public static readonly NavArea App = new(NavDestinations.Dashboard,
        [
            ("Money", [NavDestinations.Transactions, NavDestinations.Subscriptions, NavDestinations.Forecast]),
            ("Wealth", [NavDestinations.Assets, NavDestinations.Liabilities]),
            ("Tools", [NavDestinations.Alerts, NavDestinations.Automation]),
        ],
        [NavDestinations.Dashboard with { Title = "Home" }, NavDestinations.Transactions, NavDestinations.Subscriptions, NavDestinations.Assets]);

    public static readonly NavArea Admin = new(_adminDashboard,
        [
            ("People", [_adminUsers, new("Gift codes", Icons.Material.Filled.CardGiftcard, "Admin/GiftCodes", "nav-admin-gift-codes")]),
            ("Catalog",
            [
                new("Labels", Icons.Material.Filled.Label, "Admin/Labels", "nav-admin-labels", "Admin/AddLabel", "Admin/EditLabel"),
                new("Bonds", Icons.Material.Filled.AccountBalance, "Admin/Bonds", "nav-admin-bonds", "Admin/AddBondDetails"),
                _adminAssets,
                new("Prices", Icons.Material.Filled.PriceCheck, "Admin/Prices", "nav-admin-prices"),
            ]),
            ("System",
            [
                new("AI Providers", Icons.Material.Filled.SmartToy, "Admin/AiProviders", "nav-admin-aiproviders"),
                new("Service Keys", Icons.Material.Filled.Key, "Admin/ServiceKeys", "nav-admin-servicekeys"),
                _adminLogs,
            ]),
        ],
        [_adminDashboard, _adminUsers, _adminAssets, _adminLogs]);

    /// <summary>The pages a phone reaches only through More; Settings is in the user menu of both areas.</summary>
    public IReadOnlyList<NavDestination> OnlyInMenu { get; } = [.. Groups.SelectMany(group => group.Items).Except(BottomBar), NavDestinations.Settings];

    /// <summary>The area of <paramref name="relativePath"/>, relative to the base address. Only administrators get the admin links.</summary>
    public static NavArea For(string relativePath, ClaimsPrincipal user) =>
        relativePath.StartsWith("Admin/", StringComparison.OrdinalIgnoreCase) && user.IsInRole(nameof(UserRole.Admin)) ? Admin : App;
}