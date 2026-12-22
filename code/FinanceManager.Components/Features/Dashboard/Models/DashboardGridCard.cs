namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// A page card's stable preference id, heading, preferred large-screen width, and the sketch shown in
/// place of its content in arrange mode.
/// </summary>
public sealed record DashboardGridCard(string Id, string Title, DashboardCardSpan LargeSpan, DashboardCardPreview Preview);