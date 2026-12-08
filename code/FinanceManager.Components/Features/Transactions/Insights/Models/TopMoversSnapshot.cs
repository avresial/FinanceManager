using FinanceManager.Components.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

/// <summary>Last-rendered state of the Transactions page Top movers card.</summary>
public sealed class TopMoversSnapshot : SnapshotBase
{
    /// <summary>Owner of the data. A snapshot read for a different user is rejected rather than painted.</summary>
    public int UserId { get; set; }

    /// <summary>The filter selection the movers were ranked for (<see cref="RangeChangeModel.ScopeOf"/>); another selection rejects it.</summary>
    public string Scope { get; set; } = string.Empty;

    public TransactionTopMoversDto Movers { get; set; } = new(string.Empty, [], [], []);
}