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
    private const decimal _fetched = 101m;
    private static readonly DateTime _today = DateTime.UtcNow.Date;
    private static readonly DateTime _start = MarketCalendar.NextMarketDay(_today.AddDays(-90));

    // A trading day long past the time a source needs to publish.
    private static readonly DateTime _gapDay = MarketCalendar.NextMarketDay(_today.AddDays(-45));

    private readonly InMemoryPriceQuoteRepository _quotes = new();
    private readonly Mock<IStockPriceSource> _source = new();
    private readonly Dictionary<MarketDataProvider, Func<DateTime, bool>> _hasPrice = [];
    private readonly List<(MarketDataProvider Provider, DateTime Start, DateTime End)> _requests = [];
    private Action? _duringRequest;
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
                _duringRequest?.Invoke();
                return TradingDays(start, end).Where(_hasPrice[provider])
                    .Select(d => new StockPrice { Isin = "", Currency = currency, Date = d, PricePerUnit = _fetched }).ToList();
            });
    }

    [Fact]
    public async Task GapInTheMiddle_IsFilled_AndManualAndOtherSourcesPricesAreKept()
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => true);
        var manualDay = MarketCalendar.NextMarketDay(_gapDay.AddDays(1));
        var otherSourceDay = MarketCalendar.NextMarketDay(manualDay.AddDays(1));
        SeedAllExcept(_gapDay, manualDay, otherSourceDay);
        _quotes.Seed(Quote(manualDay, MarketDataProvider.Manual, PriceQuoteType.Manual));
        _quotes.Seed(Quote(otherSourceDay, MarketDataProvider.TwelveData, PriceQuoteType.EndOfDay));
        var before = _quotes.All.Count;

        await LoadChart();
        await LoadChartLater();

        Assert.Single(_requests);
        Assert.Equal(before + 1, _quotes.All.Count);
        Assert.Equal(_fetched, PriceOn(_gapDay));
        Assert.Equal(_stored, PriceOn(manualDay));
        Assert.Equal(_stored, PriceOn(otherSourceDay));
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
        await LoadChartLater();
        Assert.Equal(2, _requests.Count);

        await LoadChartLater();
        await LoadChartLater(_start.AddDays(14));
        Assert.True(await CreateSut().EnsureQuotesAsync(_listing.Id, _start, _today, Ct));
        Assert.Equal(2, _requests.Count);

        Wait(TimeSpan.FromDays(29));
        await LoadChart();
        Assert.Equal(2, _requests.Count);

        Wait(TimeSpan.FromDays(2));
        await LoadChart();
        await LoadChartLater();
        await LoadChartLater();
        Assert.Equal(4, _requests.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    public async Task OnePageLoad_AsksOneSource_AndALaterOneFillsWhatTheFirstCouldNot(int gapDays)
    {
        var gapEnd = _gapDay.AddDays(gapDays);
        AddSource(MarketDataProvider.AlphaVantage, d => d > gapEnd);
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept([.. TradingDays(_gapDay, gapEnd)]);

        // Several charts of one page.
        await LoadChart();
        await LoadChart();
        await LoadChart(_start.AddDays(14));
        Assert.Equal(MarketDataProvider.AlphaVantage, Assert.Single(_requests).Provider);

        await LoadChartLater();
        await LoadChartLater();

        Assert.Equal([MarketDataProvider.AlphaVantage, MarketDataProvider.TwelveData], _requests.Select(x => x.Provider));
        Assert.All(TradingDays(_gapDay, gapEnd), d => Assert.Contains(_quotes.All, q => q.PriceTime.Date == d));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task PeriodInThePastWithoutAnyPrice_AsksSourcesUntilOneHasIt_AndIsRemembered(int daysAround)
    {
        // One source has only recent prices, the other has everything but the holiday.
        AddSource(MarketDataProvider.AlphaVantage, d => d > _today.AddDays(-10));
        AddSource(MarketDataProvider.TwelveData, d => d != _gapDay);

        for (var i = 0; i < 2; i++)
        {
            await CreateSut().GetNativePriceSeriesAsync(_listing.Id, _gapDay.AddDays(-daysAround), _gapDay.AddDays(daysAround), Ct);
            Wait(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(2, _requests.Count);
        Assert.All(_listing.MarketDataSymbols, s => Assert.Null(s.LastError));
    }

    [Fact]
    public async Task PeriodOfTodayOnly_RefreshesOldPrices_ButNotOnEveryCall()
    {
        AddSource(MarketDataProvider.AlphaVantage, d => d < _today);

        await LoadChart(_today);
        await LoadChartLater(_today);

        // At the weekend such a period has no trading day at all.
        Assert.Equal(MarketCalendar.IsMarketDay(_today) ? 1 : 0, _requests.Count);
    }

    [Fact]
    public async Task ChartsWithDifferentStarts_DoNotTakeTurnsAsking()
    {
        var earlierStart = MarketCalendar.NextMarketDay(_start.AddDays(-60));
        var earlierHoliday = MarketCalendar.NextMarketDay(_start.AddDays(-30));
        AddSource(MarketDataProvider.AlphaVantage, d => d != _gapDay && d != earlierHoliday);

        await LoadChart();
        await LoadChartLater(earlierStart);
        Assert.Equal(2, _requests.Count);

        await LoadChartLater();
        await LoadChartLater(earlierStart);
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task PricesPublishedLate_AreAskedForAgainADayLater()
    {
        var published = false;
        var lastPublished = _today.AddDays(-14);
        AddSource(MarketDataProvider.AlphaVantage, d => d <= lastPublished || published);

        await LoadChart();
        await LoadChartLater();
        Assert.Single(_requests);

        published = true;
        Wait(TimeSpan.FromDays(1));
        await LoadChart();
        await LoadChartLater();

        Assert.Equal(2, _requests.Count);
        Assert.Equal(_fetched, PriceOn(MarketCalendar.LastMarketDay(_today)));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void MissingDay_IsAskedForAgain_OnlyIfItWasUnderThreeDaysOldWhenTheSourceAnswered(int ageWhenAsked, bool askAgain)
    {
        var day = MarketCalendar.NextMarketDay(_today.AddDays(-14));
        var symbol = AddSource(MarketDataProvider.AlphaVantage, _ => true);
        symbol.PricesAskedFrom = DateOnly.FromDateTime(_start);
        symbol.PricesAskedAt = new DateTimeOffset(day.AddDays(ageWhenAsked), TimeSpan.Zero);
        SeedAllExcept(day);

        Assert.Equal(askAgain, PriceQuoteCoverage.SourcesToAsk(_quotes.All, [symbol], _start, _today, hasPriceToShow: true).Count == 1);
    }

    [Fact]
    public async Task PeriodBeforeTheFirstPrice_IsNotAskedForOnEveryCall()
    {
        AddSource(MarketDataProvider.AlphaVantage, d => d > _gapDay);

        await LoadChart();
        await LoadChartLater();

        Assert.Single(_requests);
    }

    [Fact]
    public async Task FailedSource_IsNotAskedAboutAGap_DuringItsCooldown()
    {
        var symbol = AddSource(MarketDataProvider.AlphaVantage, _ => false);
        SeedAllExcept(_gapDay);

        await LoadChart();
        Wait(TimeSpan.FromMinutes(14));
        await LoadChart();
        Assert.Single(_requests);
        Assert.Null(symbol.PricesAskedAt);

        Wait(TimeSpan.FromMinutes(2));
        await LoadChart();
        Assert.Equal(2, _requests.Count);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)]
    public async Task SourceThatFailsWhileAnotherAnswered_WaitsADay_ButOnlyFifteenMinutesAfterAUsedUpLimit(bool limit, int requestsAfterFifteenMinutes)
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => limit && _requests.Count > 1
            || (limit ? throw new PriceSourceLimitException() : false));
        AddSource(MarketDataProvider.TwelveData, d => d != _gapDay);
        SeedAllExcept(_gapDay);

        await LoadChart();
        await LoadChartLater();
        Assert.Equal(2, _requests.Count);

        Wait(TimeSpan.FromMinutes(15));
        await LoadChart();
        Assert.Equal(requestsAfterFifteenMinutes, _requests.Count);
        Assert.Equal(limit, _quotes.All.Any(q => q.PriceTime.Date == _gapDay));

        Wait(TimeSpan.FromDays(1));
        await LoadChart();
        Assert.Equal(3, _requests.Count);
    }

    // A wrong symbol that was corrected, or a split the source has adjusted for.
    [Theory]
    [InlineData(5)]
    [InlineData(400)]
    public async Task SourceWithNewPrices_ReplacesAllItsOwnPrices(int oldPrice)
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => true);
        SeedAllExcept(_gapDay);
        foreach (var quote in _quotes.All) quote.Price = oldPrice;

        await LoadChart();

        Assert.Equal(TradingDays(_start, _today).Count(), _quotes.All.Count);
        Assert.All(_quotes.All, q => Assert.Equal(_fetched, q.Price));
    }

    [Theory]
    [InlineData("corrected", true)]
    [InlineData("corrected", false)]
    [InlineData("disabled", true)]
    [InlineData("removed", true)]
    public async Task AnswerForASymbolChangedDuringTheRequest_IsNeitherStoredNorRecorded(string change, bool hasPrices)
    {
        var symbol = AddSource(MarketDataProvider.AlphaVantage, _ => hasPrices);
        SeedAllExcept(_gapDay);
        MarketDataSymbol changed = new()
        {
            Id = symbol.Id,
            AssetListingId = symbol.AssetListingId,
            Provider = symbol.Provider,
            Symbol = change == "corrected" ? "OTHER" : symbol.Symbol,
            IsEnabled = change != "disabled"
        };
        _duringRequest = () =>
        {
            _listing.MarketDataSymbols.Clear();
            if (change != "removed") _listing.MarketDataSymbols.Add(changed);
        };

        await LoadChart();

        Assert.Single(_requests);
        Assert.All(_quotes.All, q => Assert.Equal(_stored, q.Price));
        Assert.DoesNotContain(_quotes.All, q => q.PriceTime.Date == _gapDay);
        Assert.Null(changed.PricesAskedAt);
        Assert.Null(changed.LastError);
    }

    [Theory]
    [InlineData(-14, true)]
    [InlineData(14, false)]
    public async Task SourceOnAnotherScaleThanTheStoredPrices_DoesNotFillAGap_AndIsNotAskedAgain(int splitDaysAfterGap, bool filled)
    {
        // The stored source does not adjust for a split of 4 for 1, the asked one does.
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept(_gapDay);
        foreach (var quote in _quotes.All.Where(q => q.PriceTime.Date < _gapDay.AddDays(splitDaysAfterGap)))
            quote.Price = _stored * 4;
        var before = _quotes.All.Select(q => (q.PriceTime, q.Price)).ToList();

        await LoadChart();
        await LoadChartLater();

        Assert.Single(_requests);
        Assert.Equal(filled, _quotes.All.Any(q => q.PriceTime.Date == _gapDay));
        Assert.Equal(before, _quotes.All.Where(q => q.PriceTime.Date != _gapDay).Select(q => (q.PriceTime, q.Price)));
    }

    // The first source fails, its limit is used up, it has only old prices, or it has no currency.
    [Theory]
    [InlineData("fails", 20)]
    [InlineData("fails", 24 * 60)]
    [InlineData("limit", 20)]
    [InlineData("limit", 24 * 60)]
    [InlineData("old prices", 24 * 60)]
    [InlineData("no currency", 24 * 60)]
    public async Task FirstSourceThatCannotHelp_DoesNotKeepTheNextOneFromBeingAsked(string problem, int minutesBetweenLoads)
    {
        var lastPrice = _today.AddDays(-14);
        var first = AddSource(MarketDataProvider.AlphaVantage,
            d => problem == "limit" ? throw new PriceSourceLimitException() : problem == "old prices" && d <= lastPrice);
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept([.. TradingDays(lastPrice.AddDays(1), _today)]);
        if (problem == "no currency")
        {
            _listing.TradingCurrency = null;
            _listing.MarketDataSymbols.Single(s => s != first).Currency = "USD";
        }

        await LoadChart();
        Wait(TimeSpan.FromMinutes(minutesBetweenLoads));
        await LoadChart();

        Assert.Equal(problem == "no currency" ? 1 : 2, _requests.Count);
        Assert.Equal(MarketDataProvider.TwelveData, _requests[^1].Provider);
        Assert.Equal(_fetched, PriceOn(MarketCalendar.LastMarketDay(_today)));
    }

    [Fact]
    public async Task WorkingSource_KeepsItsPriority_WhenNewDaysAreMissing()
    {
        var first = AddSource(MarketDataProvider.AlphaVantage, _ => true);
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept([.. TradingDays(_today.AddDays(-14), _today)]);
        first.PricesAskedFrom = DateOnly.FromDateTime(_start);
        first.PricesAskedAt = first.UpdatedAt = new DateTimeOffset(_today.AddDays(-14), TimeSpan.Zero);

        await LoadChart();

        Assert.Equal(MarketDataProvider.AlphaVantage, Assert.Single(_requests).Provider);
    }

    [Fact]
    public async Task PageWithOnlyAnOlderPrice_AsksOneSource()
    {
        AddSource(MarketDataProvider.AlphaVantage, _ => false);
        AddSource(MarketDataProvider.TwelveData, _ => false);
        _quotes.Seed(Quote(_start, MarketDataProvider.AlphaVantage, PriceQuoteType.EndOfDay));

        for (var chart = 0; chart < 3; chart++) await LoadChart(_today.AddDays(-30));

        Assert.Single(_requests);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(400, false)]
    public async Task PeriodAfterTheLastPriceOfAnotherSource_IsComparedWithThatPrice(int otherSourcePrice, bool stored)
    {
        AddSource(MarketDataProvider.TwelveData, _ => true);
        SeedAllExcept([.. TradingDays(_gapDay, _today)]);
        foreach (var quote in _quotes.All) quote.Price = otherSourcePrice;

        await LoadChart(_gapDay.AddDays(14));

        Assert.Single(_requests);
        Assert.Equal(stored, _quotes.All.Any(q => q.PriceTime.Date >= _gapDay));
    }

    private Task LoadChartLater(DateTime? start = null)
    {
        Wait(TimeSpan.FromMinutes(1));
        return LoadChart(start);
    }

    private decimal PriceOn(DateTime day) => Assert.Single(_quotes.All, q => q.PriceTime.Date == day).Price;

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

    private void Wait(TimeSpan time)
    {
        foreach (var symbol in _listing.MarketDataSymbols)
        {
            symbol.PricesAskedAt -= time;
            symbol.UpdatedAt = symbol.UpdatedAt == default ? default : symbol.UpdatedAt - time;
        }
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