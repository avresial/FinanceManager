using FinanceManager.Components.Features.Transactions.Insights.Models;
using FinanceManager.Contracts.Dashboard;
using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Transactions.Insights.Components;

/// <summary>
/// The largest inflows and outflows of the page's selection. <see cref="TransactionsInsights"/> loads them, because it outlives the switch between
/// the desktop column and the mobile drawer, which renders this card anew.
/// </summary>
public partial class TopMoversCard : ComponentBase
{
    private TopMoversMode _mode = TopMoversMode.All;

    /// <summary>The movers to show; null while nothing is painted yet (loading) or after a failed first load.</summary>
    [Parameter] public TransactionTopMoversDto? Model { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback OnRetry { get; set; }

    private void OnModeChanged(TopMoversMode mode) => _mode = mode;
}