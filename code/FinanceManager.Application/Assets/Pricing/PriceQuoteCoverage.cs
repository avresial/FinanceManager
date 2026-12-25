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

    /// <summary>Sources can publish a price this many days late.</summary>
    private const int _publishingDays = 3;

    /// <summary>The same for days that were less than <see cref="_publishingDays"/> days old when it answered.</summary>
    private static readonly TimeSpan _askAgainForRecentDaysAfter = TimeSpan.FromDays(1);

    private static readonly TimeSpan _failedFetchCooldown = TimeSpan.FromMinutes(15);

    /// <summary>Leaves the next source to a later page load, so that no page waits for several sources in a row.</summary>
    private static readonly TimeSpan _timeBetweenSources = TimeSpan.FromMinutes(1);

    /// <summary>The cooldown when another source has already answered, so that a broken source is not retried for each holiday.</summary>
    private static readonly TimeSpan _failedFetchCooldownWhenAnswered = TimeSpan.FromDays(1);

    /// <summary>
    /// The sources worth a request for [<paramref name="start"/>, <paramref name="end"/>]; empty when the
    /// stored quotes are enough or when asking again would only repeat an answer or a recent failure.
    /// <paramref name="symbols"/> are in priority order. As one call may ask only the first source, those that could
    /// not help last time come after the others; otherwise a broken source would keep a working one from being asked.
    /// </summary>
    /// <param name="hasPriceToShow">Whether the listing has any price at or before <paramref name="end"/>.</param>
    public static IReadOnlyList<MarketDataSymbol> SourcesToAsk(
        IReadOnlyList<PriceQuote> existing, IReadOnlyList<MarketDataSymbol> symbols, DateTime start, DateTime end, bool hasPriceToShow)
    {
        var missing = MissingDays(existing, start, end);
        if (missing.Count == 0) return [];

        if (hasPriceToShow && symbols.Any(s => DateTimeOffset.UtcNow - s.UpdatedAt < _timeBetweenSources)) return [];

        var notAsked = symbols.Where(s => !WasAskedFor(s, missing[0], missing[^1])).ToList();
        var hasAnswer = notAsked.Count < symbols.Count;
        return notAsked
            .Where(s => s.LastError is null || DateTimeOffset.UtcNow - s.UpdatedAt >= Cooldown(s))
            .OrderBy(s => CouldNotHelp(s, missing) ? s.UpdatedAt : DateTimeOffset.MinValue)
            .ToList();

        TimeSpan Cooldown(MarketDataSymbol symbol) => hasAnswer && symbol.LastError != PriceSourceLimitException.LimitReached
            ? _failedFetchCooldownWhenAnswered
            : _failedFetchCooldown;
    }

    /// <summary>
    /// The first day to check for a window that starts on <paramref name="start"/>. Today often has no price yet, so
    /// a window without an earlier trading day is judged by the days before it.
    /// </summary>
    public static DateTime CheckStart(DateTime start, DateTime end)
    {
        var today = DateTime.UtcNow.Date;
        return MarketCalendar.HasMarketDay(start, end) && MarketCalendar.NextMarketDay(start) == today
            ? today.AddDays(-FetchLookbackDays)
            : start.Date;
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

    /// <summary>
    /// Trading days without a price, oldest first. Up to 7 days at either end of the window are tolerated, so a
    /// chart that ends today does not send a request on every new day.
    /// </summary>
    public static IReadOnlyList<DateTime> MissingDays(IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end)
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
        for (var date = first; date <= last; date = date.AddDays(1))
        {
            if (MarketCalendar.IsMarketDay(date) && !dates.Contains(date)) missing.Add(date);
        }

        return missing;
    }

    /// <summary>
    /// Whether the last request to <paramref name="symbol"/> failed, or left out a day that is still missing although
    /// it was old enough to be published.
    /// </summary>
    private static bool CouldNotHelp(MarketDataSymbol symbol, IReadOnlyList<DateTime> missing)
    {
        if (symbol.LastError is not null) return true;
        if (AskedFrom(symbol) is not DateTime from || symbol.PricesAskedAt is not DateTimeOffset askedAt) return false;

        var lastPublishedDay = MarketCalendar.LastMarketDay(askedAt.UtcDateTime.Date.AddDays(-_publishingDays));
        return lastPublishedDay >= from && missing.Contains(lastPublishedDay);
    }

    private static bool WasAskedFor(MarketDataSymbol symbol, DateTime firstDay, DateTime lastDay)
    {
        if (AskedFrom(symbol) is not DateTime from || symbol.PricesAskedAt is not DateTimeOffset askedAt || firstDay < from)
            return false;

        // Sources can publish late, so a day that was still recent when they answered is asked for again a day later.
        var ageWhenAsked = (askedAt.UtcDateTime.Date - lastDay).Days;
        return ageWhenAsked >= _publishingDays
            || (ageWhenAsked >= 0 && DateTimeOffset.UtcNow - askedAt < _askAgainForRecentDaysAfter);
    }

    public static DateTimeOffset DayStart(DateTime date) => new(date.Date, TimeSpan.Zero);

    public static DateTimeOffset DayEnd(DateTime date) => new DateTimeOffset(date.Date, TimeSpan.Zero).AddDays(1).AddTicks(-1);
}