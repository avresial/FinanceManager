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
    private TopMoversMode _mode;

    [Parameter] public TopMoversMode Mode { get; set; } = TopMoversMode.All;
    [Parameter] public EventCallback<TopMoversMode> ModeChanged { get; set; }

    /// <summary>The movers to show; null while nothing is painted yet (loading) or after a failed first load.</summary>
    [Parameter] public TransactionTopMoversDto? Model { get; set; }
    /// <summary>The model is the previous selection's: show it dimmed until the new one arrives.</summary>
    [Parameter] public bool IsStale { get; set; }
    [Parameter] public bool HasError { get; set; }
    [Parameter] public EventCallback OnRetry { get; set; }

    protected override void OnParametersSet() => _mode = Mode;

    private async Task OnModeChanged(TopMoversMode mode)
    {
        _mode = mode;
        await ModeChanged.InvokeAsync(mode);
    }
}