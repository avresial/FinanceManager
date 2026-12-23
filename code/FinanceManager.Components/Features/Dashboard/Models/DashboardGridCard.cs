namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// A page card's stable preference id, heading, large-screen width range while the page picks the width, the
/// widths the user can choose instead, and the sketch shown in place of its content in arrange mode.
/// <paramref name="Widths"/> lists only widths the card looks good at. It may go beyond
/// <paramref name="LargeSpan"/>, which alone decides what the page does by itself.
/// </summary>
public sealed record DashboardGridCard(string Id, string Title, DashboardCardSpan LargeSpan,
    IReadOnlyList<DashboardCardWidth> Widths, DashboardCardPreview Preview);