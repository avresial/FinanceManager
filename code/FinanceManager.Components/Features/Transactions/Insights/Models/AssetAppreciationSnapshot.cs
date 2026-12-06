using FinanceManager.Components.Shared.Models;
using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Insights.Models;

public sealed class AssetAppreciationSnapshot : SnapshotBase
{
    public int UserId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public List<AssetAppreciationGroupDto> Groups { get; set; } = [];
}