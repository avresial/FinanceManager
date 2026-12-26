using FinanceManager.Domain.Assets.Entities;
using System.Linq.Expressions;

namespace FinanceManager.Domain.Assets.Services;

/// <summary>
/// The one rule for which saved price of a listing counts: the latest day wins, and on the same day a manual price wins
/// over every market price, whichever was saved later. Both prices stay saved, so removing the manual one is enough to
/// make the market price count again.
/// </summary>
public static class PriceOfTheDay
{
    private static readonly Expression<Func<PriceQuote, bool>> _isManual =
        quote => quote.QuoteType == PriceQuoteType.Manual || quote.Provider == MarketDataProvider.Manual;

    private static readonly Func<PriceQuote, bool> _isManualCompiled = _isManual.Compile();

    public static bool IsManual(this PriceQuote quote) => _isManualCompiled(quote);

    public static IQueryable<PriceQuote> OnlyManual(this IQueryable<PriceQuote> quotes) => quotes.Where(_isManual);

    /// <summary>Orders the prices of one listing for a query. Every saved price has the start of its day as its time.</summary>
    public static IQueryable<PriceQuote> BestFirst(this IQueryable<PriceQuote> quotes) =>
        quotes.OrderByDescending(quote => quote.PriceTime).ThenByDescending(_isManual);

    /// <summary>The price that counts on each day for which one listing has a price.</summary>
    public static Dictionary<DateTime, PriceQuote> BestPerDay(this IEnumerable<PriceQuote> quotes) => quotes
        .GroupBy(quote => quote.PriceTime.Date)
        .ToDictionary(day => day.Key, day => day.OrderByDescending(IsManual).ThenByDescending(quote => quote.PriceTime).First());
}