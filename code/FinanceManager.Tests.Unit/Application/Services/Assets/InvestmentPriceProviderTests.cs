using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class InvestmentPriceProviderTests
{
    private static readonly Currency _usd = new(1, "USD", "$");

    private readonly Mock<IAssetListingRepository> _listingRepository = new();
    private readonly Mock<IMarketDataSymbolRepository> _symbolRepository = new();
    private readonly InMemoryPriceQuoteRepository _priceQuoteRepository = new();
    private readonly Mock<IStockPriceSource> _priceSource = new() { CallBase = true };
    private readonly Mock<ICurrencyRepository> _currencyRepository = new();
    private readonly Mock<ICurrencyExchangeService> _currencyExchangeService = new();
    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly Mock<IGuestSessionAccessor> _guestSessionAccessor = new();
    private readonly Mock<IExternalServiceConfigService> _configService = new();

    public InvestmentPriceProviderTests()
    {
        _configService
            .Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExternalServiceConfiguration());

        _symbolRepository
            .Setup(x => x.RecordFetchResult(It.IsAny<long>(), It.IsAny<DateTimeOffset?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // GetOrAdd echoes back a currency with the requested short name.
        _currencyRepository
            .Setup(x => x.GetOrAdd(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string shortName, string? symbol, CancellationToken _) => new Currency(0, shortName, symbol ?? shortName));
    }

    private InvestmentPriceProvider CreateSut() => new(
        _listingRepository.Object,
        _priceQuoteRepository,
        new PriceQuoteIngestionService(
            _symbolRepository.Object,
            _priceQuoteRepository,
            _priceSource.Object,
            _currencyRepository.Object,
            _configService.Object,
            LoggerFactory.Create(_ => { }).CreateLogger<PriceQuoteIngestionService>(), _cache),
        _currencyRepository.Object,
        _currencyExchangeService.Object,
        _cache,
        LoggerFactory.Create(_ => { }).CreateLogger<InvestmentPriceProvider>(),
        _guestSessionAccessor.Object);

    [Fact]
    public async Task GetPricePerUnit_DoesNotReuseAnotherGuestSandboxesCachedListing()
    {
        var asOf = new DateTime(2024, 6, 7);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        var quote = new PriceQuote
        {
            AssetListingId = 10,
            Price = 100m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(asOf, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        };
        _priceQuoteRepository.Seed(quote);
        _guestSessionAccessor.SetupGet(x => x.IsGuest).Returns(true);
        _guestSessionAccessor.SetupGet(x => x.GuestUserId).Returns(-1);
        Assert.Equal(100m, await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken));

        // A second sandbox reuses the listing id but has its own seeded price.
        quote.Price = 200m;
        _guestSessionAccessor.SetupGet(x => x.GuestUserId).Returns(-2);
        Assert.Equal(200m, await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken));

        _guestSessionAccessor.SetupGet(x => x.GuestUserId).Returns(-1);
        Assert.Equal(100m, await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetStoredPricesPerUnit_MatchesTheSinglePriceForEveryDay(bool nativeOnly)
    {
        _listingRepository.Setup(x => x.Get(It.IsAny<long>(), It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        // Two providers price 7 June, a manual price beats a market one, listing 11 stopped long before the range.
        Seed(1, 10, new DateTime(2024, 6, 3), 100m, MarketDataProvider.AlphaVantage);
        Seed(3, 10, new DateTime(2024, 6, 7), 130m, MarketDataProvider.AlphaVantage);
        Seed(2, 10, new DateTime(2024, 6, 7), 120m, MarketDataProvider.Stooq);
        Seed(4, 10, new DateTime(2024, 6, 12), 140m, MarketDataProvider.Manual);
        Seed(5, 10, new DateTime(2024, 6, 12), 150m, MarketDataProvider.AlphaVantage);
        Seed(6, 11, new DateTime(2023, 1, 2), 50m, MarketDataProvider.AlphaVantage);
        (long, DateTime)[] requests =
        [
            .. new[] { 3, 5, 8, 9, 11, 12, 14 }.Select(day => (10L, new DateTime(2024, 6, day, 0, 0, 0, DateTimeKind.Utc))),
            .. new[] { 3, 14 }.Select(day => (11L, new DateTime(2024, 6, day, 0, 0, 0, DateTimeKind.Utc))),
        ];

        var prices = nativeOnly
            ? await CreateSut().GetStoredPricesInTargetCurrencyAsync(requests, _usd, TestContext.Current.CancellationToken)
            : await CreateSut().GetStoredPricesPerUnitAsync(requests, _usd, TestContext.Current.CancellationToken);

        Assert.Equal(nativeOnly ? 0 : 1, _priceQuoteRepository.BestFirstReads); // Never the whole history between the days.
        Assert.Equal(requests.Length, prices.Count);
        // Two sources that are not enabled tie on 7 June: the one saved first counts.
        Assert.Equal(120m, prices[(10, requests[2].Item2)]);
        Assert.Equal(140m, prices[(10, requests[5].Item2)]);
        foreach (var (listingId, date) in requests)
        {
            _cache.Remove($"INVEST_PRICE_USD_{date:yyyyMMdd}_{listingId}_0");
            Assert.Equal(await CreateSut().GetPriceInTargetCurrencyAsync(listingId, _usd, date, TestContext.Current.CancellationToken), prices[(listingId, date)]);
        }

        void Seed(long id, long listingId, DateTime day, decimal price, MarketDataProvider provider) => _priceQuoteRepository.Seed(new PriceQuote
        {
            Id = id,
            AssetListingId = listingId,
            Provider = provider,
            Price = price,
            Currency = "USD",
            PriceTime = new DateTimeOffset(day, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });
    }

    [Fact]
    public async Task GetStoredPricesPerUnit_LeavesOutWhatOnlyTheSinglePriceMayResolve()
    {
        var day = new DateTime(2024, 6, 7, 0, 0, 0, DateTimeKind.Utc);
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Price = 100m,
            Currency = "EUR",
            PriceTime = new DateTimeOffset(day),
            QuoteType = PriceQuoteType.EndOfDay
        });
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.NotFound());

        // No rate (the USD fallback) and no quote at all (a provider fetch).
        var prices = await CreateSut().GetStoredPricesPerUnitAsync([(10, day), (11, day)], new Currency(0, "PLN", "zł"), TestContext.Current.CancellationToken);

        Assert.Empty(prices);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetStoredPricesPerUnit_StopsWhenTheCallerLeaves()
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var requests = SeedEuroQuotes();
        CancellationToken received = default;
        // The lookup answers anyway, like a cached rate does.
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((Currency _, Currency _, DateTime _, CancellationToken token) =>
            {
                received = token;
                caller.Cancel();
                return Task.FromResult<CurrencyExchangeRateResult>(new CurrencyExchangeRateResult.Success(2m));
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().GetStoredPricesPerUnitAsync(requests, _usd, caller.Token));

        Assert.Equal(caller.Token, received);
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetStoredPricesPerUnit_AfterAFailedRead_ReturnsEveryPrice()
    {
        var requests = SeedEuroQuotes();
        _currencyExchangeService
            .SetupSequence(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.Success(2m))
            .ThrowsAsync(new IOException("Connection dropped."))
            .ReturnsAsync(new CurrencyExchangeRateResult.Success(3m));

        await Assert.ThrowsAsync<IOException>(() => CreateSut().GetStoredPricesPerUnitAsync(requests, _usd, TestContext.Current.CancellationToken));
        var prices = await CreateSut().GetStoredPricesPerUnitAsync(requests, _usd, TestContext.Current.CancellationToken);

        // The price read before the failure is kept; the failed one was not stored as anything.
        Assert.Equal([200m, 300m], requests.Select(request => prices[request]));
    }

    [Fact]
    public async Task GetStoredPricesPerUnit_StopsAtTheFirstDayWithoutAnyRate()
    {
        // The quote of 7 June also prices the later days.
        (long, DateTime)[] requests = [.. SeedEuroQuotes(), .. new[] { 10, 11, 12 }.Select(day => (10L, new DateTime(2024, 6, day, 0, 0, 0, DateTimeKind.Utc)))];
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.NotFound());

        var prices = await CreateSut().GetStoredPricesPerUnitAsync(requests, new Currency(0, "PLN", "zł"), TestContext.Current.CancellationToken);

        Assert.Empty(prices);
        // The direct rate and the USD fallback of the first day only.
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [Fact]
    public async Task GetStoredPricesPerUnit_GoesOnPastAUsdFallback()
    {
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        var requests = SeedEuroQuotes();
        // A newer foreign quote must win over an older native one, even when FX is unavailable.
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Price = 90m,
            Currency = "PLN",
            PriceTime = new DateTimeOffset(requests[0].Item2.AddDays(-1)),
            QuoteType = PriceQuoteType.EndOfDay
        });
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency to, DateTime _, CancellationToken _) => to.ShortName == "USD"
                ? new CurrencyExchangeRateResult.Success(1.5m)
                : new CurrencyExchangeRateResult.NotFound());
        var pln = new Currency(0, "PLN", "zł");

        Assert.Empty(await CreateSut().GetStoredPricesInTargetCurrencyAsync(requests, pln, TestContext.Current.CancellationToken));
        _currencyExchangeService.VerifyNoOtherCalls();

        var prices = await CreateSut().GetStoredPricesPerUnitAsync(requests, pln, TestContext.Current.CancellationToken);

        Assert.Equal([150m, 150m], requests.Select(request => prices[request]));
        // The fallback is not a PLN price, so it is not cached as one.
        Assert.Equal(0m, await CreateSut().GetPriceInTargetCurrencyAsync(10, pln, requests[0].Item2, TestContext.Current.CancellationToken));
    }

    private (long, DateTime)[] SeedEuroQuotes()
    {
        (long, DateTime)[] requests = [(10L, new DateTime(2024, 6, 6, 0, 0, 0, DateTimeKind.Utc)), (10L, new DateTime(2024, 6, 7, 0, 0, 0, DateTimeKind.Utc))];
        foreach (var (listingId, date) in requests)
        {
            _priceQuoteRepository.Seed(new PriceQuote
            {
                AssetListingId = listingId,
                Price = 100m,
                Currency = "EUR",
                PriceTime = new DateTimeOffset(date),
                QuoteType = PriceQuoteType.EndOfDay
            });
        }

        return requests;
    }

    private static AssetListing Listing(string tradingCurrency = "USD", decimal multiplier = 1m) => new()
    {
        Id = 10,
        AssetId = 1,
        Ticker = "CSPX",
        ExchangeMic = "XLON",
        ExchangeName = "London Stock Exchange",
        TradingCurrency = tradingCurrency,
        PriceMultiplier = multiplier,
        IsActive = true,
        MarketDataSymbols =
        [
            new MarketDataSymbol
            {
                Id = 100,
                AssetListingId = 10,
                Provider = MarketDataProvider.AlphaVantage,
                Symbol = "CSPX.LON",
                IsPrimary = true,
                IsEnabled = true
            }
        ]
    };

    private static StockPrice Price(decimal value, DateTime date) =>
        new() { Isin = string.Empty, PricePerUnit = value, Currency = _usd, Date = date };

    [Fact]
    public async Task GetPricePerUnit_ServesCachedQuote_WithoutFetching()
    {
        var asOf = new DateTime(2024, 6, 3);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 123m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(asOf, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(123m, result);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetPricePerUnit_FetchesPersistsAndReturns_WhenNoQuoteCached()
    {
        var asOf = new DateTime(2024, 6, 3);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(200m, asOf)]);

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(200m, result);
        var stored = Assert.Single(_priceQuoteRepository.All);
        Assert.Equal(200m, stored.Price);
        Assert.Equal("USD", stored.Currency);
        Assert.Equal(MarketDataProvider.AlphaVantage, stored.Provider);
        Assert.Equal(100, stored.MarketDataSymbolId);
    }

    [Fact]
    public async Task GetPricePerUnit_UsesProviderPriorityAndFallsBackToItsOwnSymbol()
    {
        var asOf = new DateTime(2024, 6, 3);
        var listing = Listing();
        listing.MarketDataSymbols.Add(new MarketDataSymbol
        {
            Id = 200,
            AssetListingId = 10,
            Provider = MarketDataProvider.TwelveData,
            Symbol = "CSPX:LSE",
            IsEnabled = true
        });
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(listing);
        _priceSource.SetupGet(x => x.SupportsProviderSelection).Returns(true);
        _priceSource.Setup(x => x.GetPriority(MarketDataProvider.TwelveData)).Returns(50);
        _priceSource.Setup(x => x.GetPriority(MarketDataProvider.AlphaVantage)).Returns(100);
        _priceSource
            .Setup(x => x.GetDailySeries(
                MarketDataProvider.TwelveData,
                "CSPX:LSE",
                It.IsAny<string>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<Currency>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _priceSource
            .Setup(x => x.GetDailySeries(
                MarketDataProvider.AlphaVantage,
                "CSPX.LON",
                It.IsAny<string>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<Currency>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(200m, asOf)]);

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(200m, result);
        var stored = Assert.Single(_priceQuoteRepository.All);
        Assert.Equal(MarketDataProvider.AlphaVantage, stored.Provider);
        Assert.Equal(100, stored.MarketDataSymbolId);
    }

    [Fact]
    public async Task GetPricePerUnit_SkipsSwitchedOffProvider_WithoutRecordingAFailure()
    {
        var asOf = new DateTime(2024, 6, 3);
        var config = new ExternalServiceConfiguration { IsEnabled = false };
        _configService.Setup(x => x.GetServiceAsync("Eodhd", It.IsAny<CancellationToken>())).ReturnsAsync(config);
        var listing = Listing();
        var symbol = Assert.Single(listing.MarketDataSymbols);
        symbol.Provider = MarketDataProvider.Eodhd;
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(listing);
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(200m, asOf)]);
        var ct = TestContext.Current.CancellationToken;

        await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, ct);

        Assert.Empty(_priceQuoteRepository.All);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _symbolRepository.Verify(
            x => x.RecordFetchResult(It.IsAny<long>(), It.IsAny<DateTimeOffset?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);

        config.IsEnabled = true;
        Assert.Equal(200m, await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, ct));
    }

    [Fact]
    public async Task GetPricePerUnit_NormalisesGbxWithMultiplier_AndConvertsToTarget()
    {
        var asOf = new DateTime(2024, 6, 3);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBX", 0.01m));
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(500m, asOf)]); // 500 GBX
        // Normalised 5 GBP → USD at 1.25 = 6.25
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.Is<Currency>(c => c.ShortName == "GBP"), It.Is<Currency>(c => c.ShortName == "USD"), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.Success(1.25m));

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(6.25m, result);
        var stored = Assert.Single(_priceQuoteRepository.All);
        Assert.Equal(5m, stored.Price);
        Assert.Equal("GBP", stored.Currency);
        Assert.Equal(500m, stored.RawPrice);
        Assert.Equal("GBX", stored.RawCurrency);
    }

    [Fact]
    public async Task GetPricePerUnitResult_WhenTodayRateIsNotPublished_ReturnsRetryMessageWithoutUsdFallback()
    {
        var todayUtc = DateTime.UtcNow.Date;
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBP"));
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "GBP",
            PriceTime = new DateTimeOffset(MarketCalendar.LastMarketDay(todayUtc), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var pending = new CurrencyExchangeRateResult.NotYetPublished(todayUtc, todayUtc.AddDays(1));
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(
                It.Is<Currency>(c => c.ShortName == "GBP"),
                _usd,
                todayUtc, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pending);

        var result = await CreateSut().GetPricePerUnitResultAsync(
            10,
            _usd,
            todayUtc,
            TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceResult.NotYetPublished(pending.Message, todayUtc.AddDays(1)), result);
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Trade-price recovery persists this price against the trade's currency, so a USD-fallback
    // amount must never come back from GetPriceInTargetCurrencyAsync (#1147).
    [Theory]
    [InlineData(true, 120, 120)]
    [InlineData(false, 0, 125)]
    public async Task GetPriceInTargetCurrency_WithoutDirectRate_ReturnsZeroWhileGeneralPriceFallsBackToUsd(
        bool directRateAvailable,
        int expectedTargetCurrencyPrice,
        int expectedGeneralPrice)
    {
        var asOf = new DateTime(2024, 6, 3);
        var eur = new Currency(2, "EUR", "€");
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBP"));
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "GBP",
            PriceTime = new DateTimeOffset(asOf, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.Is<Currency>(c => c.ShortName == "GBP"), It.Is<Currency>(c => c.ShortName == "EUR"), asOf, It.IsAny<CancellationToken>()))
            .ReturnsAsync(directRateAvailable
                ? new CurrencyExchangeRateResult.Success(1.2m)
                : new CurrencyExchangeRateResult.NotFound());
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.Is<Currency>(c => c.ShortName == "GBP"), It.Is<Currency>(c => c.ShortName == "USD"), asOf, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.Success(1.25m));
        var sut = CreateSut();
        var ct = TestContext.Current.CancellationToken;

        var targetCurrencyPrice = await sut.GetPriceInTargetCurrencyAsync(10, eur, asOf, ct);
        var generalPrice = await sut.GetPricePerUnitAsync(10, eur, asOf, ct);

        Assert.Equal(expectedTargetCurrencyPrice, targetCurrencyPrice);
        Assert.Equal(expectedGeneralPrice, generalPrice);
    }

    [Fact]
    public async Task GetPricePerUnit_ReturnsZero_WhenNoSymbolConfigured()
    {
        var asOf = new DateTime(2024, 6, 3);
        var listing = Listing();
        listing.MarketDataSymbols.Clear();
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(listing);

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, asOf, TestContext.Current.CancellationToken);

        Assert.Equal(0m, result);
        Assert.Empty(_priceQuoteRepository.All);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_CarriesLastKnownPriceForward_OnDaysWithoutQuote()
    {
        var mon = new DateTime(2024, 1, 1); // Monday
        var wed = new DateTime(2024, 1, 3);
        var fri = new DateTime(2024, 1, 5);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, mon), Price(110m, wed)]);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, mon, fri, TestContext.Current.CancellationToken);

        Assert.Equal(100m, series[mon]);
        Assert.Equal(100m, series[new DateTime(2024, 1, 2)]); // Tue carries Monday forward
        Assert.Equal(110m, series[wed]);
        Assert.Equal(110m, series[new DateTime(2024, 1, 4)]); // Thu carries Wednesday forward
        Assert.Equal(110m, series[fri]);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_ReusesSparseHistory_WithoutFetchingWhenBoundariesCovered()
    {
        var start = new DateTime(2024, 1, 1); // Monday
        var end = new DateTime(2024, 1, 31); // Wednesday
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());

        // Seed sparse data: one quote near start (within 7-day tolerance), one near end.
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 1, 5), TimeSpan.Zero), // Friday, within [1st, 8th]
            QuoteType = PriceQuoteType.EndOfDay
        });
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 110m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 1, 29), TimeSpan.Zero), // Monday, within [24th, 31st]
            QuoteType = PriceQuoteType.EndOfDay
        });

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        // No fetch should occur; sparse series should be used as-is.
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.NotEmpty(series);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_FetchesWhenStartBoundaryMissing()
    {
        var start = new DateTime(2024, 1, 1); // Monday
        var end = new DateTime(2024, 1, 31); // Wednesday
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());

        // Seed only end boundary coverage (no data within [1st, 8th]).
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 110m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 1, 29), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, new DateTime(2024, 1, 3)), Price(110m, new DateTime(2024, 1, 29))]);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        // Fetch must occur due to missing start boundary.
        _priceSource.Verify(
            x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.NotEmpty(series);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_FetchesWhenEndBoundaryMissing()
    {
        var start = new DateTime(2024, 1, 1); // Monday
        var end = new DateTime(2024, 1, 31); // Wednesday
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());

        // Seed only start boundary coverage (no data within [24th, 31st]).
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 1, 5), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, new DateTime(2024, 1, 5)), Price(110m, new DateTime(2024, 1, 29))]);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        // Fetch must occur due to missing end boundary.
        _priceSource.Verify(
            x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.NotEmpty(series);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_UsesBulkPersistence_OnFetch()
    {
        var start = new DateTime(2024, 1, 1); // Monday
        var end = new DateTime(2024, 1, 5); // Friday
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());

        var priceData = new[]
        {
            Price(100m, new DateTime(2024, 1, 1)),
            Price(102m, new DateTime(2024, 1, 2)),
            Price(104m, new DateTime(2024, 1, 3))
        };

        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(priceData);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        // All prices should be persisted in a single UpsertRange call, verified by checking the stored count.
        Assert.Equal(priceData.Length, _priceQuoteRepository.All.Count);
        Assert.Equal(1, _priceQuoteRepository.BulkUpsertCalls);
        Assert.NotEmpty(series);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_FillsFxRateGapsFromNearestKnownRate_WithoutPerDayLookups()
    {
        var mon = new DateTime(2024, 1, 1);
        var wed = new DateTime(2024, 1, 3);
        var thu = new DateTime(2024, 1, 4);
        var fri = new DateTime(2024, 1, 5);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBP"));

        // Quotes cover both range boundaries so no price fetch is needed.
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "GBP",
            PriceTime = new DateTimeOffset(mon, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 110m,
            Currency = "GBP",
            PriceTime = new DateTimeOffset(wed, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        // The bulk FX prefetch only knows Monday and Thursday; the gaps must reuse those rates.
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "GBP"), _usd, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(mon, 1.2m), (thu, 1.3m)]);
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.Is<Currency>(c => c.ShortName == "GBP"), _usd, fri, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.Success(1.4m));

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, mon, fri, TestContext.Current.CancellationToken);

        Assert.Equal(120m, series[mon]);                       // 100 × 1.2
        Assert.Equal(120m, series[new DateTime(2024, 1, 2)]);  // carries Monday's rate forward
        Assert.Equal(132m, series[wed]);                       // 110 × 1.2
        Assert.Equal(143m, series[thu]);                       // 110 × 1.3
        Assert.Equal(154m, series[fri]);                       // closing day resolves its own rate

        // No per-day point conversions may happen for the gap days.
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>()),
            Times.Never);
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), _usd, fri, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleDaySeries_UsesOnlyAPublishedRateWithinTheLeadIn(bool published)
    {
        var today = DateTime.UtcNow.Date;
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBP"));
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Price = 100m,
            Currency = "GBP",
            PriceTime = new DateTimeOffset(MarketCalendar.LastMarketDay(today)),
            QuoteType = PriceQuoteType.EndOfDay
        });
        _currencyExchangeService.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd,
            It.IsAny<DateTime>(), today, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime from, DateTime _, CancellationToken _) =>
                published && from == today.AddDays(-7) ? [(today.AddDays(-1), 1.2m)] : []);
        _currencyExchangeService.Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), _usd, today, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrencyExchangeRateResult.NotYetPublished(today, today.AddDays(1)));

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, today, today, TestContext.Current.CancellationToken);

        if (published) Assert.Equal(120m, Assert.Single(series).Value);
        else Assert.Empty(series);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public async Task GetPricePerUnitSeries_ClosingPriceMatchesPointDespiteWeekendQuotes(int endDay)
    {
        var friday = new DateTime(2024, 6, 7);
        var end = new DateTime(2024, 6, endDay);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        foreach (var (date, price) in new[] { (friday, 100m), (friday.AddDays(1), 200m), (friday.AddDays(2), 300m) })
            _priceQuoteRepository.Seed(new PriceQuote
            {
                AssetListingId = 10,
                Price = price,
                Currency = "USD",
                PriceTime = new DateTimeOffset(date, TimeSpan.Zero),
                QuoteType = PriceQuoteType.EndOfDay
            });

        var sut = CreateSut();
        var point = await sut.GetPricePerUnitAsync(10, _usd, end, TestContext.Current.CancellationToken);
        var series = await sut.GetPricePerUnitSeriesAsync(10, _usd, friday, end, TestContext.Current.CancellationToken);

        Assert.Equal(100m, point);
        Assert.Equal(point, series[end]);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(true, 7)]
    [InlineData(true, 8)]
    public async Task GetPricePerUnitSeries_ClosingPricePrefersExactFxAndCarriesOnlyWhilePending(bool pending, int age)
    {
        var end = new DateTime(2024, 6, 7);
        var start = end.AddDays(-age);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing("GBP"));
        foreach (var date in new[] { start, end })
            _priceQuoteRepository.Seed(new PriceQuote
            {
                AssetListingId = 10,
                Price = 100m,
                Currency = "GBP",
                PriceTime = new DateTimeOffset(date, TimeSpan.Zero),
                QuoteType = PriceQuoteType.EndOfDay
            });
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), _usd, It.IsAny<DateTime>(), end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 1.2m), (end, null)]);
        _currencyExchangeService
            .Setup(x => x.GetExchangeRateResultAsync(It.IsAny<Currency>(), _usd, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pending
                ? new CurrencyExchangeRateResult.NotYetPublished(end, end.AddDays(1))
                : new CurrencyExchangeRateResult.Success(1.5m));

        var sut = CreateSut();
        var series = await sut.GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);
        var point = await sut.GetPricePerUnitAsync(10, _usd, end, TestContext.Current.CancellationToken);

        Assert.Equal(pending ? 0m : 150m, point);
        if (pending && age > 7) Assert.False(series.ContainsKey(end));
        else Assert.Equal(pending ? 120m : point, series[end]);
        Assert.Equal(120m, series[start]);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_SkipsFetch_WhenLastAttemptFailedWithinCooldown()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 5);
        var listing = Listing();
        listing.MarketDataSymbols.First().LastError = "rate limited";
        listing.MarketDataSymbols.First().UpdatedAt = DateTimeOffset.UtcNow;
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(listing);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.Empty(series);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_RetriesFetch_WhenLastFailureIsOlderThanCooldown()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 5);
        var listing = Listing();
        listing.MarketDataSymbols.First().LastError = "rate limited";
        listing.MarketDataSymbols.First().UpdatedAt = DateTimeOffset.UtcNow.AddHours(-1);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(listing);
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, start)]);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        Assert.NotEmpty(series);
        _priceSource.Verify(
            x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EnsureQuotes_FetchesAndPersists_WhenRangeIsEmpty()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 5);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, start), Price(105m, end)]);

        var covered = await CreateSut().EnsureQuotesAsync(10, start, end, TestContext.Current.CancellationToken);

        Assert.True(covered);
        Assert.Equal(2, _priceQuoteRepository.All.Count);
        _currencyExchangeService.Verify(
            x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>()),
            Times.Never);
    }

    [Fact]
    public async Task EnsureQuotes_DoesNotFetch_WhenRangeAlreadyCovered()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 5);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 100m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 1, 3), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var covered = await CreateSut().EnsureQuotesAsync(10, start, end, TestContext.Current.CancellationToken);

        Assert.True(covered);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task EnsureQuotes_ReturnsFalse_WhenProviderHasNoData()
    {
        var start = new DateTime(2024, 1, 1);
        var end = new DateTime(2024, 1, 5);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var covered = await CreateSut().EnsureQuotesAsync(10, start, end, TestContext.Current.CancellationToken);

        Assert.False(covered);
        Assert.Empty(_priceQuoteRepository.All);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task EnsureQuotes_ReturnsFalse_ForInvalidListingId(long listingId)
    {
        var covered = await CreateSut().EnsureQuotesAsync(listingId, new DateTime(2024, 1, 1), new DateTime(2024, 1, 5), TestContext.Current.CancellationToken);

        Assert.False(covered);
    }

    [Fact]
    public async Task EnsureQuotes_ReturnsFalse_WhenListingDoesNotExist()
    {
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync((AssetListing?)null);

        var covered = await CreateSut().EnsureQuotesAsync(10, new DateTime(2024, 1, 1), new DateTime(2024, 1, 5), TestContext.Current.CancellationToken);

        Assert.False(covered);
    }

    // Exchanges are shut at weekends, so no provider publishes a Saturday or Sunday close. The
    // tests below pin the two halves of that: weekend dates read the preceding Friday, and no
    // weekend date is ever asked of the (rate-limited) provider chain.
    // Week used throughout: Fri 2024-06-07, Sat 8th, Sun 9th, Mon 10th, Fri 14th.

    [Fact]
    public async Task GetPricePerUnit_OnWeekend_ServesPrecedingFridayClose_WithoutFetching()
    {
        var friday = new DateTime(2024, 6, 7);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 123m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(friday, TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var saturday = await CreateSut().GetPricePerUnitAsync(10, _usd, new DateTime(2024, 6, 8), TestContext.Current.CancellationToken);
        var sunday = await CreateSut().GetPricePerUnitAsync(10, _usd, new DateTime(2024, 6, 9), TestContext.Current.CancellationToken);

        Assert.Equal(123m, saturday);
        Assert.Equal(123m, sunday);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetPricePerUnit_OnWeekend_AsksProviderOnlyUpToTheFriday()
    {
        var friday = new DateTime(2024, 6, 7);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(200m, friday)]);

        var result = await CreateSut().GetPricePerUnitAsync(10, _usd, new DateTime(2024, 6, 9), TestContext.Current.CancellationToken);

        Assert.Equal(200m, result);
        _priceSource.Verify(
            x => x.GetDailySeries(
                "CSPX.LON",
                It.IsAny<string>(),
                It.Is<DateTime>(d => d == new DateTime(2024, 5, 31)),
                It.Is<DateTime>(d => d == friday),
                It.IsAny<Currency>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_OnWeekendOnlyRange_CarriesFridayForward_WithoutFetching()
    {
        var saturday = new DateTime(2024, 6, 8);
        var sunday = new DateTime(2024, 6, 9);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 150m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 6, 7), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, saturday, sunday, TestContext.Current.CancellationToken);

        Assert.Equal(150m, series[saturday]);
        Assert.Equal(150m, series[sunday]);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetPricePerUnitSeries_TrimsWeekendEdgesOffTheProviderRequest()
    {
        // Saturday → Sunday window: the provider must be asked for Mon 10th … Fri 14th only.
        var start = new DateTime(2024, 6, 8);
        var end = new DateTime(2024, 6, 16);
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceSource
            .Setup(x => x.GetDailySeries("CSPX.LON", It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Price(100m, new DateTime(2024, 6, 10)), Price(120m, new DateTime(2024, 6, 14))]);

        var series = await CreateSut().GetPricePerUnitSeriesAsync(10, _usd, start, end, TestContext.Current.CancellationToken);

        _priceSource.Verify(
            x => x.GetDailySeries(
                "CSPX.LON",
                It.IsAny<string>(),
                It.Is<DateTime>(d => d == new DateTime(2024, 6, 10)),
                It.Is<DateTime>(d => d == new DateTime(2024, 6, 14)),
                It.IsAny<Currency>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // The trailing weekend still reports a value — Friday's close carried forward.
        Assert.Equal(120m, series[new DateTime(2024, 6, 15)]);
        Assert.Equal(120m, series[end]);
    }

    [Fact]
    public async Task EnsureQuotes_OnWeekendOnlyRange_ReportsCoveredFromLastClose_WithoutFetching()
    {
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());
        _priceQuoteRepository.Seed(new PriceQuote
        {
            AssetListingId = 10,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 150m,
            Currency = "USD",
            PriceTime = new DateTimeOffset(new DateTime(2024, 6, 7), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay
        });

        var covered = await CreateSut().EnsureQuotesAsync(10, new DateTime(2024, 6, 8), new DateTime(2024, 6, 9), TestContext.Current.CancellationToken);

        Assert.True(covered);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task EnsureQuotes_OnWeekendOnlyRange_DoesNotCallProvider_EvenWithNoHistory()
    {
        _listingRepository.Setup(x => x.Get(10, It.IsAny<CancellationToken>())).ReturnsAsync(Listing());

        var covered = await CreateSut().EnsureQuotesAsync(10, new DateTime(2024, 6, 8), new DateTime(2024, 6, 9), TestContext.Current.CancellationToken);

        Assert.False(covered);
        _priceSource.Verify(
            x => x.GetDailySeries(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>Minimal in-memory <see cref="IPriceQuoteRepository"/> so fetch→store→read flows are exercised end-to-end.</summary>
    internal sealed class InMemoryPriceQuoteRepository : IPriceQuoteRepository
    {
        private readonly List<PriceQuote> _quotes = [];
        private long _nextId = 1;

        public IReadOnlyList<PriceQuote> All => _quotes;
        public int BulkUpsertCalls { get; private set; }

        /// <summary>Acts as if the source was replaced during the fetch.</summary>
        public bool RefuseFetched { get; set; }
        public Action? AfterBatchPointRead { get; set; }

        public Task<IReadOnlyDictionary<long, DateTimeOffset>> GetFirstQuoteTimes(IReadOnlyCollection<long> listingIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<long, DateTimeOffset>>(_quotes.Where(q => listingIds.Contains(q.AssetListingId) && q.Price > 0m)
                .GroupBy(q => q.AssetListingId).ToDictionary(g => g.Key, g => g.Min(q => q.PriceTime)));

        public void Seed(PriceQuote quote) => _quotes.Add(quote);

        public Task<PriceQuote?> Get(long id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_quotes.FirstOrDefault(x => x.Id == id));

        public Task<PriceQuote?> GetLatestOnOrBefore(long assetListingId, DateTimeOffset asOf, MarketDataProvider? provider = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(_quotes
                .Where(x => x.AssetListingId == assetListingId && x.PriceTime <= asOf && (provider is null || x.Provider == provider))
                .AsQueryable().BestFirst()
                .FirstOrDefault());

        public Task<IReadOnlyDictionary<long, PriceQuote>> GetLatestOnOrBefore(
            IReadOnlyCollection<long> listingIds, DateTimeOffset asOf, CancellationToken cancellationToken = default)
        {
            var quotes = _quotes.Where(q => listingIds.Contains(q.AssetListingId) && q.PriceTime <= asOf)
                .AsQueryable().BestFirst().GroupBy(q => q.AssetListingId).ToDictionary(g => g.Key, g => g.First());
            AfterBatchPointRead?.Invoke();
            return Task.FromResult<IReadOnlyDictionary<long, PriceQuote>>(quotes);
        }

        public Task<IReadOnlyList<PriceQuote>> GetRange(long assetListingId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PriceQuote>>(_quotes
                .Where(x => x.AssetListingId == assetListingId && x.PriceTime >= start && x.PriceTime <= end)
                .OrderBy(x => x.PriceTime)
                .ToList());

        public int BestFirstReads { get; private set; }

        public Task<IReadOnlyList<PriceQuote>> GetRangeBestFirst(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default)
        {
            BestFirstReads++;
            return Task.FromResult<IReadOnlyList<PriceQuote>>(_quotes
                .Where(x => listingIds.Contains(x.AssetListingId) && x.PriceTime >= start && x.PriceTime <= end)
                .AsQueryable().BestFirst()
                .ToList());
        }

        public Task<IReadOnlyList<PriceQuote>> GetRangeBestFirstWithSources(
            IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
            GetRangeBestFirst(listingIds, start, end, cancellationToken);

        public Task<PriceQuote> Add(PriceQuote quote, CancellationToken cancellationToken = default)
        {
            quote.Id = _nextId++;
            _quotes.Add(quote);
            return Task.FromResult(quote);
        }

        public Task<IReadOnlyList<PriceQuote>> UpsertRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default)
        {
            if (quotes.Count == 0) return Task.FromResult<IReadOnlyList<PriceQuote>>([]);

            BulkUpsertCalls++;
            var result = new List<PriceQuote>(quotes.Count);
            foreach (var quote in quotes)
            {
                var existing = _quotes.FirstOrDefault(x =>
                    x.AssetListingId == quote.AssetListingId
                    && x.Provider == quote.Provider
                    && x.PriceTime == quote.PriceTime
                    && x.QuoteType == quote.QuoteType
                    && x.MarketDataSymbolId == quote.MarketDataSymbolId);

                if (existing is not null)
                {
                    existing.Price = quote.Price;
                    existing.Currency = quote.Currency;
                    existing.RawPrice = quote.RawPrice;
                    existing.RawCurrency = quote.RawCurrency;
                    result.Add(existing);
                }
                else
                {
                    quote.Id = _nextId++;
                    _quotes.Add(quote);
                    result.Add(quote);
                }
            }

            return Task.FromResult<IReadOnlyList<PriceQuote>>(result);
        }

        public Task<IReadOnlyList<PriceQuote>> UpsertFetched(MarketDataSymbol source, IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default) =>
            RefuseFetched ? Task.FromResult<IReadOnlyList<PriceQuote>>([]) : UpsertRange(quotes, cancellationToken);

        public Task<bool> DeleteManual(long assetListingId, DateOnly day, CancellationToken cancellationToken = default) =>
            Task.FromResult(_quotes.RemoveAll(x => x.AssetListingId == assetListingId && x.IsManual() && DateOnly.FromDateTime(x.PriceTime.Date) == day) > 0);

        public Task<bool> Delete(long id, CancellationToken cancellationToken = default)
        {
            var removed = _quotes.RemoveAll(x => x.Id == id);
            return Task.FromResult(removed > 0);
        }
    }
}