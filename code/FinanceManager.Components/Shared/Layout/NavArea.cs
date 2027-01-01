using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using MudBlazor;
using System.Security.Claims;

namespace FinanceManager.Components.Shared.Layout;

/// <summary>The links of one part of the app. The menu, the user menu and the bottom bar are the same everywhere and only show another area.</summary>
/// <param name="Dashboard">The first link of the menu.</param>
/// <param name="Groups">The menu below Dashboard, in order.</param>
/// <param name="BottomBar">The pages with their own place in the bottom bar.</param>
public sealed record NavArea(NavDestination Dashboard, IReadOnlyList<(string Title, IReadOnlyList<NavDestination> Items)> Groups, IReadOnlyList<NavDestination> BottomBar)
{
    private static readonly NavDestination _adminDashboard = new("Dashboard", Icons.Material.Outlined.Dashboard, Icons.Material.Filled.Dashboard, "Admin/Dashboard", "nav-admin-dashboard");
    private static readonly NavDestination _adminUsers = new("Users", Icons.Material.Outlined.People, Icons.Material.Filled.People, "Admin/Users", "nav-admin-users");
    private static readonly NavDestination _adminAssets = new("Assets", Icons.Material.Outlined.Inventory2, Icons.Material.Filled.Inventory2, "Admin/Assets", "nav-admin-assets");
    private static readonly NavDestination _adminLogs = new("Logs", Icons.Material.Outlined.ReportProblem, Icons.Material.Filled.ReportProblem, "Admin/Logs", "nav-admin-logs");

    /// <summary>The app with every link.</summary>
    public static readonly NavArea App = CreateApp(NavDestinations.Assets, NavDestinations.Liabilities);

    private static readonly NavArea _pendingApp = CreateApp(NavDestinations.Assets with { IsPending = true }, NavDestinations.Liabilities with { IsPending = true });

    public static readonly NavArea Admin = new(_adminDashboard,
        [
            ("People", [_adminUsers, new("Gift codes", Icons.Material.Outlined.CardGiftcard, Icons.Material.Filled.CardGiftcard, "Admin/GiftCodes", "nav-admin-gift-codes")]),
            ("Catalog",
            [
                new("Labels", Icons.Material.Outlined.Label, Icons.Material.Filled.Label, "Admin/Labels", "nav-admin-labels"),
                new("Bonds", Icons.Material.Outlined.AccountBalance, Icons.Material.Filled.AccountBalance, "Admin/Bonds", "nav-admin-bonds"),
                _adminAssets,
                new("Prices", Icons.Material.Outlined.PriceCheck, Icons.Material.Filled.PriceCheck, "Admin/Prices", "nav-admin-prices"),
            ]),
            ("System",
            [
                new("AI Providers", Icons.Material.Outlined.SmartToy, Icons.Material.Filled.SmartToy, "Admin/AiProviders", "nav-admin-aiproviders"),
                new("Service Keys", Icons.Material.Outlined.Key, Icons.Material.Filled.Key, "Admin/ServiceKeys", "nav-admin-servicekeys"),
                _adminLogs,
            ]),
        ],
        [_adminDashboard, _adminUsers, _adminAssets, _adminLogs]);

    /// <summary>The pages a phone reaches only through More; Settings is in the user menu of both areas.</summary>
    public IReadOnlyList<NavDestination> OnlyInMenu { get; } = [.. Groups.SelectMany(group => group.Items).Except(BottomBar), NavDestinations.Settings];

    /// <summary>The area of <paramref name="relativePath"/>, relative to the base address. Only administrators get the admin links.</summary>
    /// <param name="wealth">Which of Assets and Liabilities the user has; null keeps their places free until that is known.</param>
    public static NavArea For(string relativePath, ClaimsPrincipal user, WealthHistory? wealth)
    {
        if (relativePath.StartsWith("Admin/", StringComparison.OrdinalIgnoreCase) && user.IsInRole(nameof(UserRole.Admin))) return Admin;
        if (wealth is null) return _pendingApp;
        return CreateApp(wealth.HasHadAssets ? NavDestinations.Assets : null, wealth.HasHadLiabilities ? NavDestinations.Liabilities : null);
    }

    private static NavArea CreateApp(NavDestination? assets, NavDestination? liabilities)
    {
        List<(string Title, IReadOnlyList<NavDestination> Items)> groups =
        [
            ("Money", [NavDestinations.Transactions, NavDestinations.Subscriptions, NavDestinations.Forecast]),
            ("Wealth", [.. new[] { assets, liabilities }.OfType<NavDestination>()]),
            ("Tools", [NavDestinations.Alerts, NavDestinations.Automation]),
        ];
        return new(NavDestinations.Dashboard, [.. groups.Where(group => group.Items.Count > 0)],
            // Forecast takes the place of Assets, so the bar keeps its five places.
            [NavDestinations.Dashboard with { Title = "Home" }, NavDestinations.Transactions, NavDestinations.Subscriptions, assets ?? NavDestinations.Forecast]);
    }
}