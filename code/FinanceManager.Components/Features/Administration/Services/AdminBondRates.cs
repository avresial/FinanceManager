using FinanceManager.Components.Features.Administration.Models;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using System.Globalization;

namespace FinanceManager.Components.Features.Administration.Services;

/// <summary>What the admin Bonds page shows of the rates of a bond, and how it reads what is typed.</summary>
public static class AdminBondRates
{
    /// <summary>Rates are stored as fractions with six decimal places, so a percentage keeps four; unit values keep four too.</summary>
    public const int DecimalPlaces = 4;

    /// <summary>Annual percentages outside these are possible but rare, so they are more likely typed wrong: 0.053 or 530 for 5.30.</summary>
    private const decimal _lowestUsualPercent = 0.5m;
    private const decimal _highestUsualPercent = 25m;

    private static readonly CultureInfo _culture = CultureInfo.InvariantCulture;

    /// <summary>
    /// The rates in the order they apply, as in <see cref="Domain.Transactions.Bonds.Valuation.BondRateSchedule"/>. Rates that
    /// never apply are listed too, so they can be corrected.
    /// </summary>
    /// <param name="rates">The rates to look at when some of the bond are left out.</param>
    public static IReadOnlyList<BondRatePeriod> GetPeriods(BondDetails bond, IEnumerable<BondCalculationMethod>? rates = null)
    {
        List<BondRatePeriod> periods = [], unreadable = [];
        DateOnly? previous = null;
        foreach (var rate in (rates ?? bond.CalculationMethods).OrderBy(rate => rate.GetLastDay()).ThenBy(rate => rate.Id))
        {
            if (rate.DateOperator != DateOperator.UntilDate || rate.GetLastDay() is not DateOnly lastDay)
            {
                unreadable.Add(new(rate, null, null, false));
                continue;
            }

            // Old data can hold the last possible day more than once, and no day follows it.
            DateOnly? start = previous is not DateOnly day ? bond.StartEmissionDate : day < DateOnly.MaxValue ? day.AddDays(1) : null;
            periods.Add(new(rate, start <= lastDay ? start : null, lastDay, previous != lastDay));
            previous = lastDay;
        }

        return [.. periods, .. unreadable];
    }

    public static BondRatePeriod? GetPeriod(BondDetails bond, DateOnly day) => GetPeriods(bond).FirstOrDefault(period => period.IsUsed && period.LastDay >= day);

    /// <summary>The last column of the list, and whether it is a rate.</summary>
    public static (string Text, bool IsRate) GetRateToday(BondDetails bond, DateOnly today)
    {
        if (!GetPeriods(bond).Any(period => period.IsUsed)) return ("No rate", false);
        if (today < bond.StartEmissionDate) return ("Upcoming", false);
        return GetPeriod(bond, today) is BondRatePeriod period ? (FormatRate(period.Rate.Rate), true) : ("Ended", false);
    }

    /// <summary>The usual last day of the rate after one that ends on <paramref name="lastDay"/>: a year later.</summary>
    public static DateOnly GetNextLastDay(DateOnly lastDay)
    {
        if (lastDay.Year >= DateOnly.MaxValue.Year - 1) return lastDay;
        var first = lastDay.AddDays(1);
        var next = first.AddYears(1);
        // A year from 29 February ends on 28 February.
        return next.Day == first.Day ? next.AddDays(-1) : next;
    }

    public static string FormatRate(decimal rate) => FormatPercent(rate * 100);

    public static string FormatPercent(decimal percent) => percent.ToString("#,0.00########", _culture) + "%";

    /// <summary>A number the way it is put into a field to be changed.</summary>
    public static string ToInput(decimal value) => value.ToString("0.##########", _culture);

    public static string ToInput(DateOnly day) => day.ToString(BondCalculationMethod.DateFormat, _culture);

    public static DateOnly? ParseDay(string text) =>
        DateOnly.TryParseExact(text, BondCalculationMethod.DateFormat, _culture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>Reads a number written with a point or a comma.</summary>
    public static decimal? ParseNumber(string text) =>
        decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, _culture, out var number) ? number : null;

    /// <summary>Reads a percentage: 4,25 and 4.25 and 4,25% are the same.</summary>
    public static decimal? ParsePercent(string text)
    {
        text = text.Trim();
        return ParseNumber(text.EndsWith('%') ? text[..^1] : text);
    }

    public static bool HasTooManyDecimals(decimal number) => decimal.Round(number, DecimalPlaces) != number;

    /// <summary>
    /// Asks about a rate that was probably typed wrong: one meant as a fraction (0.05 is 0.05%, not 5%), or one without its
    /// decimal point.
    /// </summary>
    public static string? GetHint(string text) => ParsePercent(text) switch
    {
        > 0 and < _lowestUsualPercent and decimal percent => $"{FormatPercent(percent)}, not {ToInput(percent * 100)}%?",
        > _highestUsualPercent and decimal percent => $"{FormatPercent(percent)} is unusually high.",
        _ => null,
    };

    /// <summary>What to ask before a rate is saved that was probably typed wrong; null for a usual one.</summary>
    public static string? GetWarning(decimal percent) => percent switch
    {
        < _lowestUsualPercent => $"{FormatPercent(percent)} a year is unusually low.",
        > _highestUsualPercent => $"{FormatPercent(percent)} a year is unusually high.",
        _ => null,
    };
}