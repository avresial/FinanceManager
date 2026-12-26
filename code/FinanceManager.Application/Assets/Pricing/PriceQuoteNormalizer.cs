using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;

namespace FinanceManager.Application.Assets.Pricing;

internal static class PriceQuoteNormalizer
{
    public static List<PriceQuote> Normalize(
        AssetListing listing,
        MarketDataSymbol symbol,
        string rawCurrencyName,
        IReadOnlyList<StockPrice> prices)
    {
        var normalizedCurrencyName = NormalizedCurrencyName(rawCurrencyName, listing.PriceMultiplier);
        return prices
            .Where(price => price.PricePerUnit > 0)
            // A day given twice would break the unique key of saved prices and refuse the whole answer.
            .GroupBy(price => price.Date.Date)
            .Select(day => day.Last())
            .Select(price => new PriceQuote
            {
                AssetListingId = listing.Id,
                MarketDataSymbolId = symbol.Id,
                Provider = symbol.Provider,
                Price = price.PricePerUnit * listing.PriceMultiplier,
                Currency = normalizedCurrencyName,
                PriceTime = PriceQuoteCoverage.DayStart(price.Date),
                QuoteType = PriceQuoteType.EndOfDay,
                RawPrice = price.PricePerUnit,
                RawCurrency = rawCurrencyName,
                FetchedAt = DateTimeOffset.UtcNow
            })
            .ToList();
    }

    // Normalise from the currency the prices were actually fetched in (symbol currency, falling
    // back to the listing's trading currency), so PriceQuote.Currency matches RawCurrency.
    private static string NormalizedCurrencyName(string rawCurrencyName, decimal priceMultiplier)
    {
        if (priceMultiplier == 1m)
            return rawCurrencyName;

        return DefaultCurrency.MinorQuoteUnits.TryGetValue(rawCurrencyName, out var major)
            ? major
            : rawCurrencyName;
    }
}