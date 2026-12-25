using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

/// <summary>
/// Which missing days are asked for, and how often. Every call builds new services from the stored state only,
/// so "no second request" also holds after a restart.
/// </summary>
[Trait("Category", "Unit")]
public class PriceGapTests
{
    private const decimal _stored = 100m;
    private const decimal _fetched = 200m;
    private static readonly DateTime _today = DateTime.UtcNow.Date;
    private static readonly DateTime _start = MarketCalendar.NextMarketDay(_today.AddDays(-90));

    // A trading day long past the time a source needs to publish.
    private static readonly DateTime _gapDay = MarketCalendar.NextMarketDay(_today.AddDays(-45));

    private readonly InMemoryPriceQuoteRepository _quotes = new();
    private readonly Mock<IStockPriceSource> _source = new();
    private readonly Dictionary<MarketDataProvider, Func<DateTime, bool>> _hasPrice = [];
    private readonly List<(MarketDataProvider Provider, DateTime Start, DateTime End)> _requests = [];
    private readonly AssetListing _listing = new()
    {
        Id = 10,
        Ticker = "TEST",
        TradingCurrency = "USD",
        PriceMultiplier = 1m,
        MarketDataSymbols = []
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PriceGapTests()
    {
        _source.SetupGet(x => x.SupportsProviderSelection).Returns(true);
        _source.Setup(x => x.GetPriority(It.IsAny<MarketDataProvider>())).Returns((MarketDataProvider p) => (int)p);
        _source
            .Setup(x => x.GetDailySeries(It.IsAny<MarketDataProvider>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>(),
                It.IsAny<DateTime>(), It.IsAny<Currency>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MarketDataProvider provider, string _, string _, DateTime start, DateTime end, Currency currency, CancellationToken _) =>
            {
                _requests.Add((provider, start, end));
                return TradingDays(start, end).Where(_hasPrice[provider])
                    .Select(d => new StockPrice { Isin = "", Currency = currency, Date = d, PricePerUnit = _fetched }).ToList();
            });
    }

    [Fact]
    public async Task GapInTheMiddle_IsFilled_AndOtherPricesAreKept()
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => true);
        var manualDay = MarketCalendar.NextMarketDay(_gapDay.AddDays(1));
        SeedAllExcept(_gapDay, manualDay);
        _quotes.Seed(Quote(manualDay, MarketDataProvider.Manual, PriceQuoteType.Manual));
        var before = _quotes.All.Count;

        await LoadChart();
        await LoadChart();

        Assert.Single(_requests);
        Assert.Equal(before + 1, _quotes.All.Count);
        Assert.Equal(_fetched, Assert.Single(_quotes.All, q => q.PriceTime.Date == _gapDay).Price);
        Assert.All(_quotes.All.Where(q => q.PriceTime.Date != _gapDay), q => Assert.Equal(_stored, q.Price));
    }

    [Fact]
    public async Task FullyCoveredPeriod_SendsNoRequest()
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => true);
        SeedAllExcept();

        await LoadChart();
        Assert.True(await CreateSut().EnsureQuotesAsync(_listing.Id, _start, _today, Ct));

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task HolidayNoSourceHas_CostsOneRequestPerSource_UntilTheAnswerIsOld()
    {
        AddSource(MarketDataProvider.AlphaVantage, d => d != _gapDay);
        AddSource(MarketDataProvider.TwelveData, d => d != _gapDay);
        SeedAllExcept(_gapDay);

        await LoadChart();
        await LoadChart();
        await LoadChart(_start.AddDays(14));
        Assert.True(await CreateSut().EnsureQuotesAsync(_listing.Id, _start, _today, Ct));
        Assert.Equal(2, _requests.Count);

        Age(days: 29);
        await LoadChart();
        Assert.Equal(2, _requests.Count);

        Age(days: 2);
        await LoadChart();
        Assert.Equal(4, _requests.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task PeriodInThePastWithAHoliday_IsRemembered_WithoutMarkingSourcesAsFailed(int daysAround)
    {
        // One source has only recent prices, the other has everything but the holiday.
        AddSource(MarketDataProvider.AlphaVantage, d => d > _today.AddDays(-10));
        AddSource(MarketDataProvider.TwelveData, d => d != _gapDay);

        for (var i = 0; i < 2; i++)
            await CreateSut().GetNativePriceSeriesAsync(_listing.Id, _gapDay.AddDays(-daysAround), _gapDay.AddDays(daysAround), Ct);

        Assert.Equal(2, _requests.Count);
        Assert.All(_listing.MarketDataSymbols, s => Assert.Null(s.LastError));
    }

    [Fact]
    public async Task PeriodOfTodayOnly_RefreshesOldPrices_ButNotOnEveryCall()
    {
        AddSource(MarketDataProvider.AlphaVantage, d => d < _today);

        await LoadChart(_today);
        await LoadChart(_today);

        // At the weekend such a period has no trading day at all.
        Assert.Equal(MarketCalendar.IsMarketDay(_today) ? 1 : 0, _requests.Count);
    }

    [Fact]
    public async Task BrokenSource_IsNotRetriedForAHolidayAnotherSourceAnswered_UntilTheNextDay()
    {
        var broken = AddSource(MarketDataProvider.AlphaVantage, _ => false);
        AddSource(MarketDataProvider.TwelveData, d => d != _gapDay);
        SeedAllExcept(_gapDay);

        await LoadChart();
        Assert.Equal(2, _requests.Count);

        broken.UpdatedAt = DateTimeOffset.UtcNow.AddHours(-23);
        await LoadChart();
        Assert.Equal(2, _requests.Count);

        broken.UpdatedAt = DateTimeOffset.UtcNow.AddHours(-25);
        await LoadChart();
        Assert.Equal(3, _requests.Count);
    }

    [Fact]
    public async Task ChartsWithDifferentStarts_DoNotTakeTurnsAsking()
    {
        var earlierStart = MarketCalendar.NextMarketDay(_start.AddDays(-60));
        var earlierHoliday = MarketCalendar.NextMarketDay(_start.AddDays(-30));
        AddSource(MarketDataProvider.AlphaVantage, d => d != _gapDay && d != earlierHoliday);

        await LoadChart();
        await LoadChart(earlierStart);
        Assert.Equal(2, _requests.Count);

        await LoadChart();
        await LoadChart(earlierStart);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task RecentDayPublishedLate_IsAskedForAgainADayLater()
    {
        var newerManualDay = MarketCalendar.LastMarketDay(_today);
        var lateDay = MarketCalendar.LastMarketDay(newerManualDay.AddDays(-3));
        var published = false;
        AddSource(MarketDataProvider.AlphaVantage, d => d < lateDay || published);
        SeedAllExcept([.. TradingDays(lateDay, _today)]);
        _quotes.Seed(Quote(newerManualDay, MarketDataProvider.Manual, PriceQuoteType.Manual));

        await LoadChart();
        await LoadChart();
        Assert.Single(_requests);

        published = true;
        Age(days: 1);
        await LoadChart();
        await LoadChart();

        Assert.Equal(2, _requests.Count);
        Assert.Contains(_quotes.All, q => q.PriceTime.Date == lateDay && q.Price == _fetched);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    public async Task GapTheFirstSourceCannotFill_IsFilledByTheNextOne(int gapDays)
    {
        var gapEnd = _gapDay.AddDays(gapDays);
        AddSource(MarketDataProvider.AlphaVantage, d => d > gapEnd);
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept([.. TradingDays(_gapDay, gapEnd)]);

        await LoadChart();
        await LoadChart();

        Assert.Equal([MarketDataProvider.AlphaVantage, MarketDataProvider.TwelveData], _requests.Select(x => x.Provider));
        Assert.All(TradingDays(_gapDay, gapEnd), d => Assert.Contains(_quotes.All, q => q.PriceTime.Date == d));
    }

    [Fact]
    public async Task PeriodBeforeTheFirstPrice_IsNotAskedForOnEveryCall()
    {
        AddSource(MarketDataProvider.AlphaVantage, d => d > _gapDay);

        await LoadChart();
        await LoadChart();

        Assert.Single(_requests);
    }

    [Fact]
    public async Task FailedSource_IsNotAskedAboutAGap_DuringItsCooldown()
    {
        var symbol = AddSource(MarketDataProvider.AlphaVantage, _ => false);
        SeedAllExcept(_gapDay);

        await LoadChart();
        await LoadChart();
        Assert.Single(_requests);
        Assert.Null(symbol.PricesAskedAt);

        symbol.UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-16);
        await LoadChart();
        Assert.Equal(2, _requests.Count);
    }

    [Theory]
    [InlineData(MarketDataProvider.AlphaVantage, PriceQuoteType.EndOfDay, 23, true)]
    [InlineData(MarketDataProvider.AlphaVantage, PriceQuoteType.EndOfDay, 24, false)]
    [InlineData(MarketDataProvider.TwelveData, PriceQuoteType.EndOfDay, 23, false)]
    [InlineData(MarketDataProvider.Manual, PriceQuoteType.Manual, 23, false)]
    public async Task StoredPrice_IsReplacedOnlyByItsOwnSource_WhenFetchedBeforeTheUtcDayWasOver(
        MarketDataProvider provider, PriceQuoteType type, int fetchedAfterHours, bool replaced)
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => true);
        var day = MarketCalendar.NextMarketDay(_gapDay.AddDays(1));
        SeedAllExcept(_gapDay, day);
        var quote = Quote(day, provider, type);
        quote.FetchedAt = quote.PriceTime.AddHours(fetchedAfterHours);
        _quotes.Seed(quote);

        await LoadChart();

        Assert.Single(_requests);
        Assert.Equal(replaced ? _fetched : _stored, Assert.Single(_quotes.All, q => q.PriceTime.Date == day).Price);
    }

    private Task LoadChart(DateTime? start = null) => CreateSut().GetNativePriceSeriesAsync(_listing.Id, start ?? _start, _today, Ct);

    private InvestmentPriceProvider CreateSut()
    {
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.Get(_listing.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_listing);
        var symbols = new Mock<IMarketDataSymbolRepository>();
        symbols.Setup(x => x.GetByListing(_listing.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _listing.MarketDataSymbols]);
        symbols
            .Setup(x => x.RecordFetchResult(It.IsAny<long>(), It.IsAny<DateTimeOffset?>(), It.IsAny<string?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, DateTimeOffset? success, string? error, DateOnly? askedFrom, CancellationToken _) =>
            {
                var symbol = _listing.MarketDataSymbols.Single(x => x.Id == id);
                symbol.LastError = error;
                symbol.UpdatedAt = DateTimeOffset.UtcNow;
                if (askedFrom is not null) (symbol.PricesAskedFrom, symbol.PricesAskedAt) = (askedFrom, success);
                return true;
            });
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetOrAdd(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Currency(1, "USD", "$"));
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ExternalServiceConfiguration());

        return new(
            listings.Object,
            _quotes,
            new PriceQuoteIngestionService(symbols.Object, _quotes, _source.Object, currencies.Object, config.Object, NullLogger<PriceQuoteIngestionService>.Instance),
            currencies.Object,
            Mock.Of<ICurrencyExchangeService>(),
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<InvestmentPriceProvider>.Instance);
    }

    private MarketDataSymbol AddSource(MarketDataProvider provider, Func<DateTime, bool> hasPrice)
    {
        _hasPrice[provider] = hasPrice;
        var symbol = new MarketDataSymbol { Id = (long)provider + 1, AssetListingId = _listing.Id, Provider = provider, Symbol = "TEST", IsEnabled = true };
        _listing.MarketDataSymbols.Add(symbol);
        return symbol;
    }

    private void Age(int days)
    {
        foreach (var symbol in _listing.MarketDataSymbols)
            symbol.PricesAskedAt -= TimeSpan.FromDays(days);
    }

    private void SeedAllExcept(params DateTime[] missing)
    {
        foreach (var day in TradingDays(_start, _today).Except(missing))
            _quotes.Seed(Quote(day, MarketDataProvider.AlphaVantage, PriceQuoteType.EndOfDay));
    }

    private static PriceQuote Quote(DateTime day, MarketDataProvider provider, PriceQuoteType type) => new()
    {
        AssetListingId = 10,
        Provider = provider,
        QuoteType = type,
        Price = _stored,
        Currency = "USD",
        PriceTime = new DateTimeOffset(day, TimeSpan.Zero),
        FetchedAt = new DateTimeOffset(day.AddDays(1), TimeSpan.Zero)
    };

    private static IEnumerable<DateTime> TradingDays(DateTime start, DateTime end) =>
        Enumerable.Range(0, (end - start).Days + 1).Select(i => start.AddDays(i)).Where(MarketCalendar.IsMarketDay);
}