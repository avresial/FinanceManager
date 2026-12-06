using FinanceManager.Components.Shared.Models;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>Last-rendered state of the Transactions page Range change card.</summary>
public sealed class RangeChangeSnapshot : SnapshotBase
{
    /// <summary>Owner of the data. A snapshot read for a different user is rejected rather than painted.</summary>
    public int UserId { get; set; }

    /// <summary>The filter selection the lines were computed for (<see cref="RangeChangeModel.ScopeOf"/>); another selection rejects it.</summary>
    public string Scope { get; set; } = string.Empty;

    public List<RangeChangeLine> Lines { get; set; } = [];
}