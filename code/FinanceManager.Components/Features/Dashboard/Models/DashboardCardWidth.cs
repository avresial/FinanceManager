namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// A width the user can give a card on large screens. The value is the number of grid columns out of 12 and
/// is stored in the user's preferences, so it must stay stable. No choice (Auto) is a null width.
/// </summary>
public enum DashboardCardWidth
{
    Third = 4,
    Half = 6,
    TwoThirds = 8,
    Full = 12,
}