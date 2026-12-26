using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class PriceQuoteNormalizerTests
{
    [Theory]
    [InlineData("GBX", "0.01", "GBP")]
    [InlineData("GBX", "1", "GBX")]
    [InlineData("USD", "0.01", "USD")]
    public void Normalize_PreservesRawDataAndMapsPositivePrices(string currency, string multiplier, string expectedCurrency)
    {
        var listing = new AssetListing { Id = 42, TradingCurrency = "EUR", PriceMultiplier = decimal.Parse(multiplier, System.Globalization.CultureInfo.InvariantCulture) };
        var symbol = new MarketDataSymbol { Id = 7, Provider = MarketDataProvider.YahooFinance };
        var date = new DateTime(2026, 11, 2, 15, 30, 0, DateTimeKind.Utc);
        StockPrice Price(decimal value, int day = 0) => new() { Isin = "test", Currency = new Currency(), PricePerUnit = value, Date = date.AddDays(day) };
        var before = DateTimeOffset.UtcNow;

        var quotes = PriceQuoteNormalizer.Normalize(listing, symbol, currency, [Price(0), Price(250), Price(-1), Price(100, day: 1)]);

        Assert.Equal(2, quotes.Count);
        Assert.Equal(new[] { 250m * listing.PriceMultiplier, 100m * listing.PriceMultiplier }, quotes.Select(q => q.Price));
        var quote = quotes[0];
        Assert.Equal(42, quote.AssetListingId);
        Assert.Equal(7, quote.MarketDataSymbolId);
        Assert.Equal(symbol.Provider, quote.Provider);
        Assert.Equal(250m, quote.RawPrice);
        Assert.Equal(currency, quote.RawCurrency);
        Assert.Equal(expectedCurrency, quote.Currency);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), quote.PriceTime);
        Assert.Equal(PriceQuoteType.EndOfDay, quote.QuoteType);
        Assert.InRange(quote.FetchedAt, before, DateTimeOffset.UtcNow);
    }
}