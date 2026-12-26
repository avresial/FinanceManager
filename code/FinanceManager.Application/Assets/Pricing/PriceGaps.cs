using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Trading days missing between two stored prices. Only the source that supplied the automatic price next to a gap may
/// fill it, because another source can report on a different scale (closes adjusted for splits or dividends, or not).
/// </summary>
internal static class PriceGaps
{
    /// <summary>How long a source that answered is trusted to have no price for the days it left out.</summary>
    private static readonly TimeSpan _askAgainAfter = TimeSpan.FromDays(30);

    /// <summary>Sources can publish late, so a day younger than this when asked is asked for again a day later.</summary>
    private const int _publishingDays = 3;
    private static readonly TimeSpan _askAgainForRecentDaysAfter = TimeSpan.FromDays(1);

    /// <summary>The enabled sources next to a gap that were not asked for it yet, oldest gap first.</summary>
    public static IReadOnlyList<MarketDataSymbol> SourcesToAsk(IReadOnlyList<PriceQuote> stored, IEnumerable<MarketDataSymbol> symbols)
    {
        var usable = symbols.Where(s => s.IsEnabled && !PriceQuoteCoverage.FailedRecently(s)).ToList();
        if (stored.Count == 0 || usable.Count == 0) return [];

        var priced = stored.Select(q => q.PriceTime.Date).ToHashSet();
        var neighbours = new AutomaticNeighbours(stored);
        List<MarketDataSymbol> sources = [];
        var last = priced.Max();
        for (var day = priced.Min(); day < last; day = day.AddDays(1))
        {
            if (!MarketCalendar.IsMarketDay(day) || priced.Contains(day)) continue;

            sources.AddRange(usable.Where(s => !sources.Contains(s) && !WasAskedFor(s, day) && neighbours.Include(s, day)));
        }

        return sources;
    }

    /// <summary>
    /// The fetched prices that may be stored: those that replace the source's own price, and those for a day without
    /// a market price next to one of its own. Prices of other sources stay as they are. A manual price is saved beside the
    /// market price and still counts, so the market price of its day is stored too and is there when the manual one is removed.
    /// </summary>
    public static List<PriceQuote> SelectStorable(IReadOnlyList<PriceQuote> stored, IEnumerable<PriceQuote> fetched, MarketDataSymbol symbol)
    {
        var storedByDay = stored.Where(IsAutomatic).ToLookup(q => q.PriceTime.Date);
        var neighbours = new AutomaticNeighbours(stored);
        return fetched
            .Where(q => storedByDay.Contains(q.PriceTime.Date)
                ? storedByDay[q.PriceTime.Date].Any(s => IsFrom(s, symbol))
                : neighbours.Include(symbol, q.PriceTime.Date))
            .ToList();
    }

    /// <summary>The first day <paramref name="symbol"/> was asked for, while that answer still counts.</summary>
    public static DateTime? AskedFrom(MarketDataSymbol symbol) =>
        symbol.PricesAskedFrom is DateOnly from && DateTimeOffset.UtcNow - symbol.PricesAskedAt < _askAgainAfter
            ? from.ToDateTime(TimeOnly.MinValue)
            : null;

    private static bool WasAskedFor(MarketDataSymbol symbol, DateTime day)
    {
        if (AskedFrom(symbol) is not DateTime from || symbol.PricesAskedAt is not DateTimeOffset askedAt || day < from) return false;

        return PublicationWindowElapsed(day, askedAt)
            || (day.Date <= askedAt.UtcDateTime.Date && DateTimeOffset.UtcNow - askedAt < _askAgainForRecentDaysAfter);
    }

    internal static bool PublicationWindowElapsed(DateTime day, DateTimeOffset answer) =>
        (answer.UtcDateTime.Date - day.Date).Days >= _publishingDays;

    private static bool IsFrom(PriceQuote quote, MarketDataSymbol symbol) =>
        IsAutomatic(quote) && quote.Provider == symbol.Provider && quote.MarketDataSymbolId == symbol.Id;

    private static bool IsAutomatic(PriceQuote quote) => !quote.IsManual();

    /// <summary>Finds the nearest automatic prices before and after a day; manual prices in between are skipped.</summary>
    private sealed class AutomaticNeighbours(IReadOnlyList<PriceQuote> stored)
    {
        private readonly List<IGrouping<DateTime, PriceQuote>> _days =
            [.. stored.Where(IsAutomatic).GroupBy(q => q.PriceTime.Date).OrderBy(g => g.Key)];

        public bool Include(MarketDataSymbol symbol, DateTime day)
        {
            var next = _days.FindIndex(g => g.Key > day);
            var previous = (next < 0 ? _days.Count : next) - 1;
            return (previous >= 0 && _days[previous].Any(q => IsFrom(q, symbol)))
                || (next >= 0 && _days[next].Any(q => IsFrom(q, symbol)));
        }
    }
}