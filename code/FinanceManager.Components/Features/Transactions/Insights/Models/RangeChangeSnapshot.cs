using FinanceManager.Components.Shared.Models;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>Last-rendered state of the Transactions page Range change card.</summary>
public sealed class RangeChangeSnapshot : SnapshotBase
{
    /// <summary>Owner of the data. A snapshot read for a different user is rejected rather than painted.</summary>
    public int UserId { get; set; }

    /// <summary>The filter selection the lines were computed for (<see cref="RangeChangeModel.ScopeOf"/>); another selection rejects it.</summary>
    public string Scope { get; set; } = string.Empty;

    // Older day-scoped snapshots can still paint, but only exact bounds can supply the match count.
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }

    public List<RangeChangeLine> Lines { get; set; } = [];
}