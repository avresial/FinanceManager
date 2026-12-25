using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class PriceQuoteMergeTests
{
    private static readonly DateTime _day = new(2024, 6, 12);

    [Theory]
    [InlineData(102, "USD", 1, true)]
    [InlineData(98, "usd", 7, true)]
    [InlineData(103, "USD", 1, false)]
    [InlineData(97, "USD", 1, false)]
    [InlineData(100, "EUR", 1, false)]
    [InlineData(100, "USD", 8, false)]
    public void Gap_IsFilledFromAnotherSource_OnlyIfItAgreesOnACloseSharedDay(int price, string currency, int daysToSharedDay, bool filled)
    {
        var sharedDay = _day.AddDays(-daysToSharedDay);

        var storable = PriceQuoteMerge.SelectStorable(
            [Quote(MarketDataProvider.AlphaVantage, sharedDay, 100)],
            [Quote(MarketDataProvider.Eodhd, sharedDay, price, currency), Quote(MarketDataProvider.Eodhd, _day, price, currency)],
            MarketDataProvider.Eodhd);

        Assert.Equal(filled ? [_day] : [], storable.Select(q => q.PriceTime.Date));
    }

    [Fact]
    public void Gap_IsNotFilled_WhenTheSourceAgreesOnOneSideOnly()
    {
        var storable = PriceQuoteMerge.SelectStorable(
            [Quote(MarketDataProvider.AlphaVantage, _day.AddDays(-1), 400), Quote(MarketDataProvider.AlphaVantage, _day.AddDays(1), 100)],
            [.. new[] { -1, 0, 1 }.Select(i => Quote(MarketDataProvider.Eodhd, _day.AddDays(i), 100))],
            MarketDataProvider.Eodhd);

        Assert.Empty(storable);
    }

    [Fact]
    public void Gap_IsNotFilled_WhenThereIsNoSharedDay()
    {
        var storable = PriceQuoteMerge.SelectStorable(
            [Quote(MarketDataProvider.AlphaVantage, _day.AddDays(-1), 100)], [Quote(MarketDataProvider.Eodhd, _day, 100)], MarketDataProvider.Eodhd);

        Assert.Empty(storable);
    }

    [Fact]
    public void ManualPrices_AreKept_AndDoNotDecideAboutTheScale()
    {
        var manual = Quote(MarketDataProvider.Manual, _day, 5);
        manual.QuoteType = PriceQuoteType.Manual;

        var storable = PriceQuoteMerge.SelectStorable(
            [manual], [.. new[] { -1, 0, 1 }.Select(i => Quote(MarketDataProvider.Eodhd, _day.AddDays(i), 100))], MarketDataProvider.Eodhd);

        Assert.Equal([_day.AddDays(-1), _day.AddDays(1)], storable.Select(q => q.PriceTime.Date));
    }

    private static PriceQuote Quote(MarketDataProvider provider, DateTime day, decimal price, string currency = "USD") => new()
    {
        Provider = provider,
        QuoteType = PriceQuoteType.EndOfDay,
        Price = price,
        Currency = currency,
        PriceTime = new DateTimeOffset(day, TimeSpan.Zero)
    };
}
