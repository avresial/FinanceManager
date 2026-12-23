using FinanceManager.Components.Shared.Models;
using FinanceManager.Components.Shared.Services;
namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>
/// Persisted per-user choice of which page cards are hidden, in which order the cards appear and how wide they are.
/// Stored in browser local storage through <c>ISnapshotService</c>, so preferences survive reloads
/// on the same browser but are not synced across devices.
/// </summary>
public sealed class DashboardCardVisibilitySnapshot : SnapshotBase
{
    /// <summary>Stable ids of the page cards the user has explicitly hidden.</summary>
    public List<string> HiddenCardIds { get; set; } = [];

    /// <summary>
    /// Stable ids of all page cards, hidden ones included, in the user's order. Empty when the user never
    /// moved a card, which is also how preferences saved before cards could be moved are read.
    /// </summary>
    public List<string> CardOrder { get; set; } = [];

    /// <summary>
    /// The widths the user chose, by stable card id. Cards on Auto are left out, so preferences saved before
    /// widths could be chosen read as Auto everywhere.
    /// </summary>
    public Dictionary<string, DashboardCardWidth> CardWidths { get; set; } = [];
}