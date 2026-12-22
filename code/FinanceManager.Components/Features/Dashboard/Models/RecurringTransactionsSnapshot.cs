using FinanceManager.Components.Shared.Models;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

/// <summary>Last-rendered state of the dashboard Subscriptions card.</summary>
public sealed class RecurringTransactionsSnapshot : SnapshotBase
{
    /// <summary>Owner of the data. A snapshot read for a different user is rejected rather than painted.</summary>
    public int UserId { get; set; }

    /// <summary>Currency short name the amounts were rendered with; a snapshot for another currency is rejected.</summary>
    public string Currency { get; set; } = string.Empty;

    /// <summary>The active subscriptions, each with its charges from the start of the month they were loaded in and without its entries.</summary>
    public List<RecurringTransactionResult> Data { get; set; } = [];
}