using Microsoft.AspNetCore.Components;

namespace FinanceManager.Components.Features.Dashboard.Components.Cards;

/// <summary>
/// A row of selectable bars, one per month, ending with the current month. Fills the height its flex parent leaves
/// free, and sizes its text by the nearest size container.
/// </summary>
public partial class MonthBars
{
    private decimal _top;
    private decimal _span;

    [Parameter, EditorRequired] public DateOnly FirstMonth { get; set; }

    /// <summary>One value per month. A month without a value shows a dash instead of a bar.</summary>
    [Parameter, EditorRequired] public required IReadOnlyList<decimal?> Values { get; set; }

    /// <summary>Short text at the end of a bar.</summary>
    [Parameter, EditorRequired] public required Func<decimal, string> Caption { get; set; }

    /// <summary>Full text for the month at an index, for the tooltip and screen readers.</summary>
    [Parameter, EditorRequired] public required Func<int, string> Describe { get; set; }

    [Parameter] public int Selected { get; set; }
    [Parameter] public EventCallback<int> SelectedChanged { get; set; }

    /// <summary>Draws a dashed line at this value.</summary>
    [Parameter] public decimal? Average { get; set; }

    /// <summary>Longest bar drawn in either direction, so one extreme month does not flatten the others.</summary>
    [Parameter] public decimal? Maximum { get; set; }

    protected override void OnParametersSet()
    {
        var drawn = Values.Select(value => Limit(value ?? 0)).Append(0).ToArray();
        _top = drawn.Max();
        _span = _top - drawn.Min();
        // Without any bar, zero belongs at the bottom.
        if (_span == 0) _top = _span = 1;
    }

    private decimal Limit(decimal value) => Maximum is decimal maximum ? Math.Clamp(value, -maximum, maximum) : value;

    // Distance from the top of the chart, in percent of its height.
    private decimal Offset(decimal value) => (_top - Limit(value)) * 100 / _span;
}