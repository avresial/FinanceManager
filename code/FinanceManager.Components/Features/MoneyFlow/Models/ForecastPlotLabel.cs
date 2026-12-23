namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>A text on the chart.</summary>
/// <param name="Edge">The point it belongs to, in days from the start of the forecast.</param>
/// <param name="EndsAtEdge">Whether the text ends at the point instead of starting there.</param>
/// <param name="Gap">Horizontal distance to the point, in pixels at a text size of 16px.</param>
/// <param name="Top">Height of the point in percent of the chart, from the top.</param>
/// <param name="Shift">Distance from the point down to the top of the text, in pixels at a text size of 16px.</param>
public sealed record ForecastPlotLabel(string Text, double Edge, bool EndsAtEdge, double Gap, double Top, double Shift, bool IsStrong, bool IsNegative);