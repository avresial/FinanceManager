using FinanceManager.Components.Shared.Helpers;
using System.Text.RegularExpressions;

namespace FinanceManager.Components.Features.MoneyFlow.Models;

/// <summary>The words the forecast page uses for days. A forecast is shorter than a year, so no date needs its year.</summary>
public static partial class ForecastText
{
    /// <summary>e.g. <c>28–31 Dec</c>, <c>30 Dec–1 Jan</c>, or one date when both are the same.</summary>
    public static string Span(DateOnly first, DateOnly last)
    {
        if (first == last) return DateFormatter.FormatDayMonth(last);
        var start = first.Month == last.Month ? first.Day.ToString(DateFormatter.Culture) : DateFormatter.FormatDayMonth(first);
        return $"{start}–{DateFormatter.FormatDayMonth(last)}";
    }

    /// <summary>e.g. <c>Mon, 4 Jan</c>.</summary>
    public static string ShortDay(DateOnly date) => date.ToString("ddd, d MMM", DateFormatter.Culture);

    /// <summary>e.g. <c>Monday 4 January</c>, for screen readers.</summary>
    public static string SpokenDay(DateOnly date) => date.ToString("dddd d MMMM", DateFormatter.Culture);

    /// <summary>e.g. <c>in 12 days</c>.</summary>
    public static string Distance(int days) => days switch
    {
        0 => "today",
        1 => "tomorrow",
        _ => $"in {days} days"
    };

    /// <summary>Joins the day and the month of every date in the text, so no line breaks inside a date.</summary>
    public static string KeepDates(string text) => SpaceInDate().Replace(text, "\u00a0");

    [GeneratedRegex(@"(?<=\d) (?=[A-Z][a-z]{2}\b)")]
    private static partial Regex SpaceInDate();
}