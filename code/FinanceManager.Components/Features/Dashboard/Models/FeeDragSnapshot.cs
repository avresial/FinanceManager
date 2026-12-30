using FinanceManager.Components.Shared.Models;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Last rendered fund fees card.</summary>
public sealed class FeeDragSnapshot : SnapshotBase
{
    public int UserId { get; set; }
    public int CurrencyId { get; set; }
    public DateTime AsOfDate { get; set; }
    public FeeDragCardModel Model { get; set; } = new(0m, 0m, []);
}