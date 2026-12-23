using System.Globalization;

namespace FinanceManager.Components.Features.MoneyFlow.Components;

/// <summary>
/// Places an element on the day scale that the chart, the month names and the marks share: the styles turn <c>--f</c>, a share of
/// the forecast from 0 to 1, into a position.
/// </summary>
internal static class ForecastPosition
{
    /// <summary>The middle of a day.</summary>
    public static string Middle(int offset, int horizonDays) => Share((offset - .5) / horizonDays);

    /// <summary>The point where a day starts.</summary>
    public static string Start(int offset, int horizonDays) => Share((offset - 1d) / horizonDays);

    public static string Share(double share) => string.Create(CultureInfo.InvariantCulture, $"--f:{share:0.#####}");
}