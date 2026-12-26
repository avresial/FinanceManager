using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public sealed class PriceOfTheDayTests
{
    [Fact]
    public void EnabledSourceWinsOnTheSameDayUntilAManualQuoteIsSaved()
    {
        var time = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        var former = new PriceQuote
        {
            Id = 1,
            AssetListingId = 1,
            PriceTime = time,
            FetchedAt = time.AddDays(2),
            MarketDataSymbol = new() { AssetListingId = 1, IsEnabled = false },
            QuoteType = PriceQuoteType.EndOfDay
        };
        var current = new PriceQuote
        {
            Id = 2,
            AssetListingId = 1,
            PriceTime = time,
            FetchedAt = time.AddDays(1),
            MarketDataSymbol = new() { AssetListingId = 1, IsEnabled = true },
            QuoteType = PriceQuoteType.EndOfDay
        };
        var manual = new PriceQuote { Id = 3, AssetListingId = 1, PriceTime = time, QuoteType = PriceQuoteType.Manual };
        List<PriceQuote> quotes = [former, current];

        Assert.Same(current, quotes.AsQueryable().BestFirst().First());
        Assert.Same(current, quotes.BestPerDay()[time.Date]);

        quotes.Add(manual);
        Assert.Same(manual, quotes.AsQueryable().BestFirst().First());
        Assert.Same(manual, quotes.BestPerDay()[time.Date]);

        quotes.Remove(manual);
        Assert.Same(current, quotes.AsQueryable().BestFirst().First());
        Assert.Same(current, quotes.BestPerDay()[time.Date]);
    }
}