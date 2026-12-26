using FinanceManager.Domain.Assets.Entities;
using System.Linq.Expressions;

namespace FinanceManager.Domain.Assets.Services;

/// <summary>
/// The latest day wins. On that day manual wins, then a quote from an enabled source.
/// Quotes from former sources remain available as history and as a fallback. Between two enabled sources the price saved
/// first stays the one that counts, so a later answer of a fallback source does not change a day already shown.
/// </summary>
public static class PriceOfTheDay
{
    private static readonly Expression<Func<PriceQuote, bool>> _isManual =
        quote => quote.QuoteType == PriceQuoteType.Manual || quote.Provider == MarketDataProvider.Manual;

    private static readonly Expression<Func<PriceQuote, bool>> _isAutomatic =
        quote => quote.QuoteType != PriceQuoteType.Manual && quote.Provider != MarketDataProvider.Manual;

    public static IQueryable<PriceQuote> OnlyAutomatic(this IQueryable<PriceQuote> quotes) => quotes.Where(_isAutomatic);

    private static readonly Func<PriceQuote, bool> _isManualCompiled = _isManual.Compile();

    public static bool IsManual(this PriceQuote quote) => _isManualCompiled(quote);

    public static IQueryable<PriceQuote> OnlyManual(this IQueryable<PriceQuote> quotes) => quotes.Where(_isManual);

    private static readonly Expression<Func<PriceQuote, bool>> _isFromEnabledSource = quote =>
        quote.MarketDataSymbol != null && quote.MarketDataSymbol.IsEnabled
            && quote.MarketDataSymbol.AssetListingId == quote.AssetListingId && quote.MarketDataSymbol.Provider == quote.Provider;

    private static readonly Func<PriceQuote, bool> _isFromEnabledSourceCompiled = _isFromEnabledSource.Compile();

    /// <summary>Orders the prices of one listing for a query. Every saved price has the start of its day as its time.</summary>
    public static IQueryable<PriceQuote> BestFirst(this IQueryable<PriceQuote> quotes) =>
        quotes.OrderByDescending(quote => quote.PriceTime).ThenByDescending(_isManual).ThenByDescending(_isFromEnabledSource).ThenBy(quote => quote.Id);

    /// <summary>The price that counts on each day for which one listing has a price.</summary>
    public static Dictionary<DateTime, PriceQuote> BestPerDay(this IEnumerable<PriceQuote> quotes) => quotes
        .GroupBy(quote => quote.PriceTime.Date)
        .ToDictionary(day => day.Key, day => day.OrderByDescending(IsManual).ThenByDescending(_isFromEnabledSourceCompiled)
            .ThenByDescending(quote => quote.PriceTime).ThenBy(quote => quote.Id).First());
}