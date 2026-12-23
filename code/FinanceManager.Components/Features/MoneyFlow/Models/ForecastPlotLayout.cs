namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>
/// The narrowest size at which a layout is drawn, in pixels at a text size of 16px. What fits there also fits on a wider page, so
/// nothing has to be measured in the browser. The styles give the same sizes in rem; keep them equal.
/// </summary>
/// <param name="Width">Width of the page's content.</param>
/// <param name="PastWidth">The part at the left that shows the past.</param>
/// <param name="Height">Height of the chart.</param>
/// <param name="RoomBelowZero">Kept free below the lowest point when the balance falls below zero.</param>
/// <param name="HasLabels">Whether balances are written on the chart.</param>
public sealed record ForecastPlotLayout(double Width, double PastWidth, double Height, double RoomBelowZero, bool HasLabels)
{
    public static ForecastPlotLayout Wide { get; } = new(952, 300, 230, 26, true);
    public static ForecastPlotLayout Narrow { get; } = new(288, 44, 112, 20, false);

    public double DayWidth(int horizonDays) => (Width - PastWidth) / horizonDays;
}