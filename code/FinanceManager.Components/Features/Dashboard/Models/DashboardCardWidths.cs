namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>The sets of widths the page cards offer, from what the real cards look good at.</summary>
public static class DashboardCardWidths
{
    /// <summary>Lists and small summaries: wider, their rows and figures drift apart.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> ThirdOrHalf = [DashboardCardWidth.Third, DashboardCardWidth.Half];

    /// <summary>Bar charts and distributions.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> ThirdToTwoThirds =
        [DashboardCardWidth.Third, DashboardCardWidth.Half, DashboardCardWidth.TwoThirds];

    /// <summary>Cards that read well at every width.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> ThirdToFull =
        [DashboardCardWidth.Third, DashboardCardWidth.Half, DashboardCardWidth.TwoThirds, DashboardCardWidth.Full];

    /// <summary>Holdings: a third wraps the field names.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> HalfOrTwoThirds = [DashboardCardWidth.Half, DashboardCardWidth.TwoThirds];

    /// <summary>Time series and wide summaries: a third squeezes the chart under a wrapped headline.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> HalfToFull =
        [DashboardCardWidth.Half, DashboardCardWidth.TwoThirds, DashboardCardWidth.Full];

    /// <summary>A list that moves beside its totals at full width; two thirds has no layout of its own.</summary>
    public static readonly IReadOnlyList<DashboardCardWidth> ThirdHalfOrFull =
        [DashboardCardWidth.Third, DashboardCardWidth.Half, DashboardCardWidth.Full];
}