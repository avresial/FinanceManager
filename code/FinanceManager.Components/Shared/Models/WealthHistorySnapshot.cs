namespace FinanceManager.Components.Shared.Models;

/// <summary>The last answer that decided whether the navigation shows Assets and Liabilities, for one user.</summary>
public sealed class WealthHistorySnapshot : SnapshotBase
{
    public int UserId { get; set; }
    public bool HasHadAssets { get; set; }
    public bool HasHadLiabilities { get; set; }
}