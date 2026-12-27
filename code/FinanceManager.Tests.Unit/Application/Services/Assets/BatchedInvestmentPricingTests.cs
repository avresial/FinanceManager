using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static FinanceManager.Tests.Unit.Application.Services.Assets.InvestmentPriceProviderTests;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class BatchedInvestmentPricingTests
{
    private static readonly DateTime _friday = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Currency _cad = new(11, "CAD", "CAD");
    private static readonly long[] _ids = [1, 2, 4, 3, 5, 6, 7, 8, 9];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PointPrices_MatchSingleReadsAndPreserveFetchOrderAndCache(bool allowUsdFallback)
    {
        using var candidate = new Fixture();
        using var baseline = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        var sunday = _friday.AddDays(2);
        foreach (var date in new[] { sunday, DateTime.UtcNow.Date, sunday })
        {
            var actual = await candidate.Provider.GetPricesPerUnitAsync(_ids, _cad, date, allowUsdFallback, ct);
            foreach (var id in _ids)
            {
                var expected = allowUsdFallback
                    ? await baseline.Provider.GetPricePerUnitAsync(id, _cad, date, ct)
                    : await baseline.Provider.GetPriceInTargetCurrencyAsync(id, _cad, date, ct);
                Assert.Equal(decimal.GetBits(expected), decimal.GetBits(actual[id]));
            }
        }

        Assert.Equal(baseline.Fetches, candidate.Fetches);
        Assert.Equal(new long[] { 4, 3, 3, 3 }, candidate.Fetches);
        Assert.False(candidate.Cache.TryGetValue($"INVEST_PRICE_CAD_{sunday:yyyyMMdd}_5_0", out _));
        Assert.False(candidate.Cache.TryGetValue($"INVEST_PRICE_CAD_{DateTime.UtcNow:yyyyMMdd}_7_0", out _));
        Assert.True(candidate.Cache.TryGetValue($"INVEST_PRICE_CAD_{sunday:yyyyMMdd}_1_0", out _));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(-7, 10)]
    public async Task NativeAndConvertedHistories_MatchSingleReadsAcrossCoverageBoundaries(int fromFriday, int throughFriday)
    {
        using var candidate = new Fixture();
        using var baseline = new Fixture();
        var start = _friday.AddDays(fromFriday);
        var end = _friday.AddDays(throughFriday);
        var ct = TestContext.Current.CancellationToken;

        var native = await candidate.Provider.GetNativePriceSeriesAsync(_ids, start, end, ct);
        foreach (var id in _ids)
        {
            var reference = await baseline.Provider.GetNativePriceSeriesAsync(id, start, end, ct);
            Assert.Equal(reference.Select(p => (p.Key, p.Value.Id, p.Value.Currency, p.Value.Price)),
                native[id].Select(p => (p.Key, p.Value.Id, p.Value.Currency, p.Value.Price)));
        }

        var converted = await candidate.Provider.GetPricePerUnitSeriesAsync(_ids, _cad, start, end, ct);
        foreach (var id in _ids)
        {
            var reference = await baseline.Provider.GetPricePerUnitSeriesAsync(id, _cad, start, end, ct);
            Assert.Equal(reference.Keys, converted[id].Keys);
            foreach (var (date, value) in reference)
                Assert.Equal(decimal.GetBits(value), decimal.GetBits(converted[id][date]));
        }
        Assert.Equal(baseline.Fetches, candidate.Fetches);
    }

    [Fact]
    public async Task PointBatch_UsesConcurrentCacheHitAndRejectsAnInvalidatedQuote()
    {
        using var fixture = new Fixture();
        fixture.Quotes.AfterBatchPointRead = () =>
        {
            fixture.Cache.Set($"INVEST_PRICE_CAD_{_friday:yyyyMMdd}_1_0", 111m);
            ListingPriceVersion.Renew(fixture.Cache, 2);
            fixture.Quotes.Seed(new PriceQuote
            {
                Id = 0,
                AssetListingId = 2,
                Currency = "CAD",
                Price = 222m,
                PriceTime = _friday,
                QuoteType = PriceQuoteType.Manual,
                Provider = MarketDataProvider.Manual
            });
        };

        var result = await fixture.Provider.GetPricesPerUnitAsync([1, 2], _cad, _friday, false, TestContext.Current.CancellationToken);

        Assert.Equal(111m, result[1]);
        Assert.Equal(222m, result[2]);
    }

    [Fact]
    public async Task PointBatch_CancellationAfterTheReadStopsBeforeFetchingOrPublishingPrices()
    {
        using var fixture = new Fixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        fixture.Quotes.AfterBatchPointRead = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Provider.GetPricesPerUnitAsync([3, 1, 2], _cad, _friday, true, cancellation.Token));

        Assert.Empty(fixture.Fetches);
        Assert.False(fixture.Cache.TryGetValue($"INVEST_PRICE_CAD_{_friday:yyyyMMdd}_1_0", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PointBatch_CancelsAnActiveExactRateLookup(bool duringUsdFallback)
    {
        using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var received = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupTarget = duringUsdFallback ? "USD" : "CAD";
        fixture.Rates.Setup(r => r.GetExchangeRateResultAsync(
                It.Is<Currency>(c => c.ShortName == "GBP"), It.Is<Currency>(c => c.ShortName == lookupTarget),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async (Currency _, Currency _, DateTime _, CancellationToken token) =>
            {
                received.SetResult(token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return new CurrencyExchangeRateResult.Success(1.30m);
            });

        var pending = fixture.Provider.GetPricesPerUnitAsync([6, 3], _cad, _friday, true, cancellation.Token);
        Assert.Equal(cancellation.Token, await received.Task.WaitAsync(TimeSpan.FromSeconds(5), ct));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Empty(fixture.Fetches);
        Assert.False(fixture.Cache.TryGetValue($"INVEST_PRICE_CAD_{_friday:yyyyMMdd}_6_0", out _));
    }

    [Fact]
    public async Task ConvertedBatch_CancelsAnActiveRateRangeBeforeReadingTheNextListing()
    {
        using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var received = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Rates.Setup(r => r.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async (Currency _, Currency _, DateTime _, DateTime _, CancellationToken token) =>
            {
                received.SetResult(token);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return [];
            });

        var pending = fixture.Provider.GetPricePerUnitSeriesAsync([7, 3], _cad, _friday, _friday.AddDays(2), cancellation.Token);
        Assert.Equal(cancellation.Token, await received.Task.WaitAsync(TimeSpan.FromSeconds(5), ct));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Empty(fixture.Fetches);
    }

    [Fact]
    public async Task PointBatch_DoesNotCacheARateThatCompletesAfterCancellation()
    {
        using var fixture = new Fixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        fixture.Rates.Setup(r => r.GetExchangeRateResultAsync(
                It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), cancellation.Token))
            .ReturnsAsync(() =>
            {
                cancellation.Cancel();
                return new CurrencyExchangeRateResult.Success(1.20m);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Provider.GetPricesPerUnitAsync([7, 3], _cad, _friday, true, cancellation.Token));

        Assert.False(fixture.Cache.TryGetValue($"INVEST_PRICE_CAD_{_friday:yyyyMMdd}_7_0", out _));
        Assert.Empty(fixture.Fetches);
    }

    private sealed class Fixture : IDisposable
    {
        public InMemoryPriceQuoteRepository Quotes { get; } = new();
        public MemoryCache Cache { get; } = new(new MemoryCacheOptions());
        public Mock<ICurrencyExchangeService> Rates { get; } = new();
        public List<long> Fetches { get; } = [];
        public InvestmentPriceProvider Provider { get; }
        private long _quoteId = 100;

        public Fixture()
        {
            var listings = _ids.Where(id => id != 9).ToDictionary(id => id, id => new AssetListing { Id = id });
            var listingRepository = new Mock<IAssetListingRepository>();
            listingRepository.Setup(r => r.Get(It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((long id, CancellationToken _) => listings.GetValueOrDefault(id));
            listingRepository.Setup(r => r.GetByIdsWithMarketDataSymbols(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyCollection<long> ids, CancellationToken _) => ids.Where(listings.ContainsKey).Select(id => listings[id]).ToList());

            var ingestion = new Mock<IPriceQuoteIngestionService>();
            ingestion.Setup(s => s.FetchAndStoreAsync(It.IsAny<AssetListing>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Returns((AssetListing listing, DateTime start, DateTime end, CancellationToken _) =>
                {
                    Fetches.Add(listing.Id);
                    if (listing.Id == 4)
                    {
                        Seed(4, start, "CAD", 4m);
                        Seed(4, end, "CAD", 4m);
                        ListingPriceVersion.Renew(Cache, 4);
                    }
                    return Task.CompletedTask;
                });
            var currencies = new Mock<ICurrencyRepository>();
            currencies.Setup(r => r.GetOrAdd(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string code, string symbol, CancellationToken _) => new Currency(0, code, symbol));
            Rates.Setup(r => r.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Currency from, Currency to, DateTime day, CancellationToken _) => (from.ShortName, to.ShortName) switch
                {
                    ("EUR", "CAD") when day == DateTime.UtcNow.Date =>
                        new CurrencyExchangeRateResult.NotYetPublished(day, day.AddHours(18)),
                    ("EUR", "CAD") => new CurrencyExchangeRateResult.Success(1.20m),
                    ("GBP", "USD") => new CurrencyExchangeRateResult.Success(1.30m),
                    _ => new CurrencyExchangeRateResult.NotFound()
                });
            Rates.Setup(r => r.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(),
                    It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Currency from, Currency _, DateTime fromDate, DateTime toDate, CancellationToken _) =>
                    from.ShortName == "EUR" ? [(fromDate, 1.20m), (toDate, null)] : []);

            Seed(1, _friday.AddDays(-1), "CAD", 10m);
            Seed(1, _friday, "CAD", 12m);
            Seed(1, _friday, "CAD", 13m, manual: true);
            Seed(1, _friday.AddDays(1), "CAD", 99m);
            Seed(2, _friday.AddDays(-450), "CAD", 20m);
            Seed(5, _friday, "USD", 50m);
            Seed(6, _friday, "GBP", 60m);
            Seed(7, _friday, "EUR", 70m);
            Seed(8, _friday, "CHF", 80m);
            Seed(8, _friday.AddDays(3), "CHF", 85m);

            Provider = new InvestmentPriceProvider(listingRepository.Object, Quotes, ingestion.Object, currencies.Object,
                Rates.Object, Cache, NullLogger<InvestmentPriceProvider>.Instance);
        }

        private void Seed(long listing, DateTime day, string currency, decimal price, bool manual = false) => Quotes.Seed(new PriceQuote
        {
            Id = ++_quoteId,
            AssetListingId = listing,
            PriceTime = day,
            Price = price,
            Currency = currency,
            QuoteType = manual ? PriceQuoteType.Manual : PriceQuoteType.EndOfDay,
            Provider = manual ? MarketDataProvider.Manual : MarketDataProvider.Stooq
        });

        public void Dispose() => Cache.Dispose();
    }
}
