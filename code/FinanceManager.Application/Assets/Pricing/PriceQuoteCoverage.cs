using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>Day-window helpers and the coverage rule that decides when stored quotes need a provider fetch.</summary>
internal static class PriceQuoteCoverage
{
    /// <summary>Days without a price that are tolerated at the edges of a window.</summary>
    public const int FetchLookbackDays = 7;

    /// <summary>How long a source that answered is trusted to have no price for the days it left out.</summary>
    private static readonly TimeSpan _askAgainAfter = TimeSpan.FromDays(30);

    /// <summary>The same for days that were less than <see cref="FetchLookbackDays"/> days old when it answered.</summary>
    private static readonly TimeSpan _askAgainForRecentDaysAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// The enabled sources worth a request for [<paramref name="start"/>, <paramref name="end"/>]; empty when the
    /// stored quotes are enough or when asking again would only repeat an answer.
    /// </summary>
    public static IReadOnlyList<MarketDataSymbol> SourcesToAsk(
        IReadOnlyList<PriceQuote> existing, IEnumerable<MarketDataSymbol> symbols, DateTime start, DateTime end)
    {
        var missing = MissingDays(existing, start, end);
        if (missing.Count == 0) return [];

        var enabled = symbols.Where(s => s.IsEnabled).ToList();
        var notAsked = enabled.Where(s => !WasAskedFor(s, missing[0], missing[^1])).ToList();

        // A short gap that one source has already left open is most likely an exchange holiday, so it is not
        // worth the quota of the other sources. A long gap is: the source may simply have no older history.
        return notAsked.Count == enabled.Count || HasLongGap(existing, start, end) ? notAsked : [];
    }

    /// <summary>
    /// True when the stored quotes leave more than <see cref="FetchLookbackDays"/> days without a price
    /// anywhere between the first and the last trading day of the window.
    /// </summary>
    public static bool HasLongGap(IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end)
    {
        if (existing.Count == 0) return true;

        var previous = MarketCalendar.NextMarketDay(start);
        foreach (var date in existing.Select(x => x.PriceTime.Date).Order().Append(LastRequestableDay(end)))
        {
            if ((date - previous).Days > FetchLookbackDays) return true;
            if (date > previous) previous = date;
        }

        return false;
    }

    /// <summary>The last trading day at or before <paramref name="end"/> that is not in the future.</summary>
    public static DateTime LastRequestableDay(DateTime end)
    {
        var today = DateTime.UtcNow.Date;
        return MarketCalendar.LastMarketDay(end.Date < today ? end : today);
    }

    /// <summary>The first day <paramref name="symbol"/> was asked for, while that answer still counts.</summary>
    public static DateTime? AskedFrom(MarketDataSymbol symbol) =>
        symbol.PricesAskedFrom is DateOnly from && DateTimeOffset.UtcNow - symbol.PricesAskedAt < _askAgainAfter
            ? from.ToDateTime(TimeOnly.MinValue)
            : null;

    // Trading days without a price. Today is left out because it has no close yet. Up to 7 days at either end of
    // the window are tolerated, so a chart that ends today does not send a request on every new day.
    private static List<DateTime> MissingDays(IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end)
    {
        var first = MarketCalendar.NextMarketDay(start);
        var last = LastRequestableDay(end);
        var dates = existing.Select(x => x.PriceTime.Date).Where(d => d >= first && d <= last).ToHashSet();
        if (dates.Count > 0)
        {
            var firstPriced = dates.Min();
            var lastPriced = dates.Max();
            if ((firstPriced - first).Days <= FetchLookbackDays) first = firstPriced;
            if ((last - lastPriced).Days <= FetchLookbackDays) last = lastPriced;
        }

        List<DateTime> missing = [];
        for (var date = first; date <= last && date < DateTime.UtcNow.Date; date = date.AddDays(1))
        {
            if (MarketCalendar.IsMarketDay(date) && !dates.Contains(date)) missing.Add(date);
        }

        return missing;
    }

    private static bool WasAskedFor(MarketDataSymbol symbol, DateTime firstDay, DateTime lastDay)
    {
        if (AskedFrom(symbol) is not DateTime from || symbol.PricesAskedAt is not DateTimeOffset askedAt || firstDay < from)
            return false;

        // Sources can publish late, so a day that was still recent when they answered is asked for again a day later.
        return (askedAt.UtcDateTime.Date - lastDay).Days >= FetchLookbackDays
            || (lastDay < askedAt.UtcDateTime.Date && DateTimeOffset.UtcNow - askedAt < _askAgainForRecentDaysAfter);
    }

    public static DateTimeOffset DayStart(DateTime date) => new(date.Date, TimeSpan.Zero);

    public static DateTimeOffset DayEnd(DateTime date) => new DateTimeOffset(date.Date, TimeSpan.Zero).AddDays(1).AddTicks(-1);
}