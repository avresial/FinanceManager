using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Shared;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class ManualPriceServiceTests
{
    private const long _listing = 10;
    private const long _penceListing = 11;
    private const long _listingWithoutCurrency = 12;
    private const long _poundListingWithPenceSource = 13;
    private static readonly DateTime _date = new(2024, 6, 5);
    private static readonly DateOnly _day = DateOnly.FromDateTime(_date);
    private static readonly Currency _usd = new(1, "USD", "$");

    private readonly InvestmentPriceProviderTests.InMemoryPriceQuoteRepository _quotes = new();
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly Mock<ICacheInvalidator> _invalidator = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ManualPriceServiceTests()
    {
        AssetListing[] listings =
        [
            new() { Id = _listing, TradingCurrency = "USD", PriceMultiplier = 1m },
            new() { Id = _penceListing, TradingCurrency = "GBX", PriceMultiplier = 0.01m },
            new() { Id = _listingWithoutCurrency, PriceMultiplier = 1m },
            new() { Id = _poundListingWithPenceSource, TradingCurrency = "GBP", PriceMultiplier = 0.01m }
        ];
        _listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, CancellationToken _) => [.. listings.Where(x => ids.Contains(x.Id))]);
        _listings.Setup(x => x.Get(It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, CancellationToken _) => listings.SingleOrDefault(x => x.Id == id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualPrice_CountsInEveryRead_WhicheverWasSavedLater_UntilItIsRemoved(bool manualFirst)
    {
        if (manualFirst) await Save(new ManualPriceRow(_listing, _day, 120m));
        await _quotes.UpsertRange([MarketPrice(_date, 100m)], Ct);
        if (!manualFirst) await Save(new ManualPriceRow(_listing, _day, 120m));
        // A later update of the market price changes nothing either.
        await _quotes.UpsertRange([MarketPrice(_date, 101m)], Ct);

        await AssertCounts(120m);

        Assert.True(await CreateSut().RemoveAsync(_listing, _day, Ct));
        await AssertCounts(101m);
        Assert.False(await CreateSut().RemoveAsync(_listing, _day, Ct));
    }

    [Fact]
    public async Task SaveAndRemoval_ReplaceCachedPricesOfLaterDays_AndRefreshDashboards()
    {
        _quotes.Seed(MarketPrice(_date, 100m));
        var nextDay = _date.AddDays(1);
        var prices = CreatePrices();
        Assert.Equal(100m, await prices.GetPricePerUnitAsync(_listing, _usd, nextDay, Ct));

        await Save(new ManualPriceRow(_listing, _day, 120m));
        Assert.Equal(120m, await prices.GetPricePerUnitAsync(_listing, _usd, nextDay, Ct));

        await CreateSut().RemoveAsync(_listing, _day, Ct);
        Assert.Equal(100m, await prices.GetPricePerUnitAsync(_listing, _usd, nextDay, Ct));
        _invalidator.Verify(x => x.InvalidateAllDashboards(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task MixedRequest_SavesGoodRows_AndNamesEachRefusedRow()
    {
        var future = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

        var result = await Save(
            new(_listing, _day, 120m, "usd"),
            new(999, _day, 1m),
            new(_listing, future, 1m),
            new(_listing, default, 1m),
            new(_listing, new(2024, 6, 8), 1m),
            new(_listing, _day.AddDays(1), 0m),
            new(_listing, _day.AddDays(1), 0.000000001m),
            new(_listing, _day.AddDays(1), 9999999999.999999999m),
            new(_listing, _day.AddDays(1), 1m, "EUR"),
            new(_listingWithoutCurrency, _day, 1m),
            new(_listing, _day.AddDays(2), 1m),
            new(_listing, _day.AddDays(2), 2m),
            // The same day as a refused row is not a duplicate.
            new(_listing, _day.AddDays(1), 130m));

        Assert.Equal(2, result.Saved);
        Assert.Equal([120m, 130m], _quotes.All.Select(q => q.Price));
        Assert.Equal(
        [
            (1, ManualPriceRefusal.UnknownListing),
            (2, ManualPriceRefusal.InvalidDay),
            (3, ManualPriceRefusal.InvalidDay),
            (4, ManualPriceRefusal.InvalidDay),
            (5, ManualPriceRefusal.InvalidPrice),
            (6, ManualPriceRefusal.InvalidPrice),
            (7, ManualPriceRefusal.InvalidPrice),
            (8, ManualPriceRefusal.WrongCurrency),
            (9, ManualPriceRefusal.ListingWithoutCurrency),
            (10, ManualPriceRefusal.Duplicate),
            (11, ManualPriceRefusal.Duplicate)
        ], result.Refused.Select(r => (r.Row, r.Reason)));
        Assert.All(result.Refused, r => Assert.NotEmpty(r.Message));
    }

    [Fact]
    public async Task ThousandsOfRows_AreReadAndSavedInOneStep()
    {
        var rows = Enumerable.Range(0, 4000).Select(i => new ManualPriceRow(_listing, MarketDay(i), 1m + i)).ToArray();

        Assert.Equal(4000, (await Save(rows)).Saved);

        Assert.Equal(1, _quotes.BulkUpsertCalls);
        _listings.Verify(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Once);
        _listings.VerifyNoOtherCalls();

        static DateOnly MarketDay(int i) => new DateOnly(2000, 1, 3).AddDays((i / 5 * 7) + (i % 5));
    }

    [Theory]
    [InlineData(_penceListing, 250, "GBX")]
    [InlineData(_poundListingWithPenceSource, 2.5, "GBP")]
    public async Task Price_IsSavedInTheMajorCurrency_LikeMarketPrices(long listingId, decimal price, string currency)
    {
        await Save(new ManualPriceRow(listingId, _day, price, currency));

        var quote = Assert.Single(_quotes.All);
        Assert.Equal((2.5m, "GBP", price, currency), (quote.Price, quote.Currency, quote.RawPrice, quote.RawCurrency));
    }

    private async Task AssertCounts(decimal expected)
    {
        var prices = CreatePrices();
        Assert.Equal(expected, await prices.GetPricePerUnitAsync(_listing, _usd, _date, Ct));
        Assert.Equal(expected, await prices.GetPriceInTargetCurrencyAsync(_listing, _usd, _date.AddDays(1), Ct));
        Assert.Equal([expected, expected], (await prices.GetPricePerUnitSeriesAsync(_listing, _usd, _date, _date.AddDays(1), Ct)).Values);
        // From the next day on, the price is carried from before the range.
        Assert.Equal([expected], (await prices.GetNativePriceSeriesAsync(_listing, _date.AddDays(1), _date.AddDays(1), Ct)).Values.Select(q => q.Price));
    }

    private Task<ManualPricesResult> Save(params ManualPriceRow[] rows) => CreateSut().SaveAsync(rows, Ct);

    private ManualPriceService CreateSut() => new(_listings.Object, _quotes, _cache, _invalidator.Object);

    private InvestmentPriceProvider CreatePrices() => new(_listings.Object, _quotes, Mock.Of<IPriceQuoteIngestionService>(),
        Mock.Of<ICurrencyRepository>(), Mock.Of<ICurrencyExchangeService>(), _cache, NullLogger<InvestmentPriceProvider>.Instance);

    private static PriceQuote MarketPrice(DateTime day, decimal price) => new()
    {
        AssetListingId = _listing,
        Provider = MarketDataProvider.AlphaVantage,
        QuoteType = PriceQuoteType.EndOfDay,
        Price = price,
        Currency = "USD",
        PriceTime = new DateTimeOffset(day, TimeSpan.Zero)
    };
}