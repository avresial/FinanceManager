namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>User-facing names of the card widths. A null width is Auto: the page picks the width.</summary>
public static class DashboardCardWidthExtensions
{
    /// <summary>The name used in the menu and by screen readers.</summary>
    public static string ToName(this DashboardCardWidth? width) => width switch
    {
        DashboardCardWidth.Third => "One third",
        DashboardCardWidth.Half => "Half",
        DashboardCardWidth.TwoThirds => "Two thirds",
        DashboardCardWidth.Full => "Full",
        _ => "Auto",
    };

    /// <summary>A name short enough for the narrowest tile in arrange mode.</summary>
    public static string ToShortName(this DashboardCardWidth? width) => width switch
    {
        DashboardCardWidth.Third => "1/3",
        DashboardCardWidth.Half => "1/2",
        DashboardCardWidth.TwoThirds => "2/3",
        _ => width.ToName(),
    };
}