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
/// Days missing between two stored prices. Every call builds new services from the stored state only, so
/// "no second request" also holds after a restart.
/// </summary>
[Trait("Category", "Unit")]
public class PriceGapTests
{
    private const MarketDataProvider _first = MarketDataProvider.AlphaVantage;
    private const MarketDataProvider _second = MarketDataProvider.TwelveData;
    private const decimal _stored = 100m;
    private const decimal _fetched = 400m;
    private static readonly DateTime _today = DateTime.UtcNow.Date;
    private static readonly DateTime _start = MarketCalendar.NextMarketDay(_today.AddDays(-90));
    private static readonly DateTime _gapDay = MarketCalendar.NextMarketDay(_today.AddDays(-45));

    private readonly InvestmentPriceProviderTests.InMemoryPriceQuoteRepository _quotes = new();
    private readonly Mock<IStockPriceSource> _source = new() { CallBase = true };
    private readonly Dictionary<MarketDataProvider, Func<DateTime, bool>> _hasPrice = [];
    private readonly List<MarketDataProvider> _requests = [];
    private readonly AssetListing _listing = new() { Id = 10, Ticker = "TEST", TradingCurrency = "USD", PriceMultiplier = 1m, MarketDataSymbols = [] };

    private MarketDataProvider? _switchedOff;
    private IReadOnlyList<MarketDataSymbol>? _savedSymbols;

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
                _requests.Add(provider);
                return TradingDays(start, end).Where(_hasPrice[provider])
                    .Select(d => new StockPrice { Isin = "", Currency = currency, Date = d, PricePerUnit = _fetched }).ToList();
            });
    }

    [Fact]
    public async Task FilledGap_RecordsTheCommittedFetchIndependentlyOfTheRequest()
    {
        var source = AddSource(_first);
        Seed(source, TradingDays(_start, _today).Where(day => day != _gapDay));
        var symbols = new Mock<IMarketDataSymbolRepository>();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await CreateSut(symbols).GetNativePriceSeriesAsync(_listing.Id, _start, _today, request.Token);

        Assert.Equal((_first, _fetched), PriceOn(_gapDay));
        symbols.Verify(x => x.RecordFetchResult(source.Id, It.IsAny<DateTimeOffset?>(), null, CancellationToken.None), Times.Once);
        symbols.Verify(x => x.RecordPricesAsked(source.Id, It.IsAny<DateOnly>(), It.IsAny<DateTimeOffset>(), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task CoveredPeriod_SendsNoRequest()
    {
        Seed(AddSource(_first), TradingDays(_start, _today));

        await LoadChart();
        Assert.True(await CreateSut().EnsureQuotesAsync(_listing.Id, _start, _today, Ct));

        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Gap_IsFilledOnlyByTheSourceNextToIt_AndOtherPricesAreKept()
    {
        var first = AddSource(_first);
        var second = AddSource(_second);
        var firstSourceEnd = _gapDay.AddDays(-14);
        Seed(first, TradingDays(_start, firstSourceEnd));
        Seed(second, TradingDays(firstSourceEnd.AddDays(1), _today).Where(d => d != _gapDay));

        await LoadChart();
        await LoadChart();

        Assert.Equal([_second], _requests);
        Assert.Equal((_second, _fetched), PriceOn(_gapDay));
        Assert.All(TradingDays(_start, firstSourceEnd), d => Assert.Equal((_first, _stored), PriceOn(d)));
    }

    [Fact]
    public async Task DaysWithPricesOfTheReplacedAndTheNewSource_LetTheNewSourceFillItsGap()
    {
        var replaced = AddSource(_first);
        replaced.IsEnabled = false;
        var current = AddSource(_second);
        var replacement = _gapDay.AddDays(-14);
        Seed(replaced, TradingDays(_start, _today).Where(d => d != _gapDay));
        Seed(current, TradingDays(replacement, _today).Where(d => d != _gapDay));

        await LoadChart();
        await LoadChart();

        Assert.Equal([_second], _requests);
        Assert.Equal((_second, _fetched), PriceOn(_gapDay));
        // Days that only the replaced source has keep its price.
        Assert.Equal((_first, _stored), PriceOn(_start));
        Assert.All(_quotes.All.Where(q => q.Provider == _first), q => Assert.Equal(_stored, q.Price));
    }

    [Fact]
    public async Task SourceReplacedDuringTheFetch_EndsTheFetch_AndTheNextCallAsksAgain()
    {
        AddSource(_first);
        AddSource(_second);
        _quotes.RefuseFetched = true;

        await LoadChart();

        Assert.Equal([_first], _requests);
        Assert.Empty(_quotes.All);

        _quotes.RefuseFetched = false;
        await LoadChart();

        Assert.Equal([_first, _first], _requests);
        Assert.Equal((_first, _fetched), PriceOn(_gapDay));
    }

    [Fact]
    public void DayGivenTwice_IsSavedOnce()
    {
        var source = AddSource(_first);
        var currency = new Currency(1, "USD", "$");
        StockPrice Price(decimal price) => new() { Isin = "", Currency = currency, Date = _gapDay, PricePerUnit = price };

        var quote = Assert.Single(PriceQuoteNormalizer.Normalize(_listing, source, "USD", [Price(1m), Price(2m)]));

        Assert.Equal(2m, quote.Price);
    }

    [Fact]
    public async Task ManualPriceBesideAGap_StillCounts_AndItsMarketPriceIsSavedBesideIt()
    {
        AddSource(_first);
        var source = AddSource(_second);
        var manualDays = new[] { MarketCalendar.LastMarketDay(_gapDay.AddDays(-1)), MarketCalendar.NextMarketDay(_gapDay.AddDays(1)) };
        Seed(source, TradingDays(_start, _today).Where(d => d != _gapDay && !manualDays.Contains(d)));
        foreach (var day in manualDays) _quotes.Seed(Quote(day, MarketDataProvider.Manual, null, PriceQuoteType.Manual));

        await LoadChart();

        Assert.Equal([_second], _requests);
        Assert.Equal((_second, _fetched), PriceOn(_gapDay));
        foreach (var day in manualDays)
        {
            Assert.Equal((MarketDataProvider.Manual, _stored), await PriceThatCountsOn(day));
            await _quotes.DeleteManual(_listing.Id, DateOnly.FromDateTime(day), Ct);
            Assert.Equal((_second, _fetched), await PriceThatCountsOn(day));
        }
    }

    [Fact]
    public async Task GapRequestThatRepeatsAManualDay_UpdatesOnlyTheMarketPrice()
    {
        var source = AddSource(_first);
        var manualDay = MarketCalendar.LastMarketDay(_gapDay.AddDays(-1));
        Seed(source, TradingDays(_start, _today).Where(d => d != _gapDay));
        _quotes.Seed(Quote(manualDay, MarketDataProvider.Manual, null, PriceQuoteType.Manual));

        await LoadChart();

        Assert.Equal((_first, _fetched), PriceOn(_gapDay));
        Assert.Equal((MarketDataProvider.Manual, _stored), await PriceThatCountsOn(manualDay));
        Assert.Equal(_fetched, Assert.Single(_quotes.All, q => q.PriceTime.Date == manualDay && q.Provider == _first).Price);
    }

    [Fact]
    public async Task Holiday_IsAskedForOnce_UntilTheAnswerIsThirtyDaysOld()
    {
        Seed(AddSource(_first, d => d != _gapDay), TradingDays(_start, _today).Where(d => d != _gapDay));

        await LoadChart();
        await LoadChart();
        await LoadChart(_start.AddDays(14));
        Assert.Single(_requests);

        Wait(TimeSpan.FromDays(29));
        await LoadChart();
        Assert.Single(_requests);

        Wait(TimeSpan.FromDays(2));
        await LoadChart();
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task ChartsWithDifferentStarts_DoNotTakeTurnsAsking()
    {
        var laterHoliday = MarketCalendar.NextMarketDay(_gapDay.AddDays(14));
        DateTime[] holidays = [_gapDay, laterHoliday];
        Seed(AddSource(_first, d => !holidays.Contains(d)), TradingDays(_start, _today).Where(d => !holidays.Contains(d)));

        for (var i = 0; i < 3; i++)
        {
            await LoadChart(_gapDay.AddDays(7));
            await LoadChart();
        }

        Assert.Equal(2, _requests.Count);
    }

    // A used-up limit reaches the ingestion as an empty answer or as an exception, like any other failure.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRequest_IsNotRemembered_AndRepeatedAfterFifteenMinutes(bool throws)
    {
        var source = AddSource(_first, _ => throws ? throw new HttpRequestException("limit") : false);
        Seed(source, TradingDays(_start, _today).Where(d => d != _gapDay));

        await LoadChart();
        Wait(TimeSpan.FromMinutes(14));
        await LoadChart();
        Assert.Single(_requests);
        Assert.Null(source.PricesAskedAt);

        _hasPrice[_first] = _ => true;
        Wait(TimeSpan.FromMinutes(2));
        await LoadChart();
        Assert.Equal((_first, _fetched), PriceOn(_gapDay));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("replaced")]
    public async Task GapStays_WhenTheSourceNextToItIsGone(string change)
    {
        var source = AddSource(_first);
        AddSource(_second);
        Seed(source, TradingDays(_start, _today).Where(d => d != _gapDay));
        source.IsEnabled = false;
        if (change == "replaced") AddSource(_first).Id = 99;

        await LoadChart();

        Assert.Empty(_requests);
        Assert.DoesNotContain(_quotes.All, q => q.PriceTime.Date == _gapDay);
    }

    [Fact]
    public async Task OneCall_SendsAtMostOneGapRequest()
    {
        var first = AddSource(_first);
        var second = AddSource(_second);
        var laterGapDay = MarketCalendar.NextMarketDay(_gapDay.AddDays(28));
        Seed(first, TradingDays(_start, _gapDay.AddDays(14)).Where(d => d != _gapDay));
        Seed(second, TradingDays(_gapDay.AddDays(15), _today).Where(d => d != laterGapDay));

        await LoadChart();
        Assert.Equal([_first], _requests);

        await LoadChart();
        Assert.Equal([_first, _second], _requests);
        Assert.Equal((_second, _fetched), PriceOn(laterGapDay));
    }

    [Fact]
    public async Task SwitchedOffService_DoesNotKeepAnotherSourceFromFillingItsOwnGap()
    {
        var laterGapDay = MarketCalendar.NextMarketDay(_gapDay.AddDays(28));
        Seed(AddSource(_first), TradingDays(_start, _gapDay.AddDays(14)).Where(d => d != _gapDay));
        Seed(AddSource(_second), TradingDays(_gapDay.AddDays(15), _today).Where(d => d != laterGapDay));
        _switchedOff = _first;

        await LoadChart();

        Assert.Equal([_second], _requests);
        Assert.Equal((_second, _fetched), PriceOn(laterGapDay));
    }

    [Fact]
    public async Task CallThatWaitedForAnother_SeesWhatThatOneAskedFor()
    {
        var source = AddSource(_first);
        Seed(source, TradingDays(_start, _today).Where(d => d != _gapDay));
        // The listing was read before the other call finished, the repository is asked after it.
        _savedSymbols = [new() { Id = source.Id, Provider = _first, Symbol = source.Symbol, IsEnabled = true,
            PricesAskedFrom = DateOnly.FromDateTime(_start), PricesAskedAt = DateTimeOffset.UtcNow }];

        await LoadChart();

        Assert.Empty(_requests);
    }

    // The remembered answer runs through today, so prices after the chart's end must not get lost.
    [Fact]
    public async Task GapRequestOfAPastPeriod_AlsoFillsLaterGaps()
    {
        var laterGapDay = MarketCalendar.NextMarketDay(_gapDay.AddDays(28));
        Seed(AddSource(_first), TradingDays(_start, _today).Where(d => d != _gapDay && d != laterGapDay));

        await CreateSut().GetNativePriceSeriesAsync(_listing.Id, _start, _gapDay.AddDays(7), Ct);

        Assert.Equal((_first, _fetched), PriceOn(laterGapDay));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void MissingDay_IsAskedForAgain_OnlyIfItWasUnderThreeDaysOldWhenTheSourceAnswered(int ageWhenAsked, bool askAgain)
    {
        // Recent enough for the answer itself to be valid.
        var day = MarketCalendar.NextMarketDay(_today.AddDays(-14));
        var source = AddSource(_first);
        Seed(source, TradingDays(_start, _today).Where(d => d != day));
        source.PricesAskedFrom = DateOnly.FromDateTime(_start);
        source.PricesAskedAt = new DateTimeOffset(day.AddDays(ageWhenAsked), TimeSpan.Zero);

        Assert.Equal(askAgain, PriceGaps.SourcesToAsk(_quotes.All, _listing.MarketDataSymbols).Count == 1);
    }

    [Fact]
    public async Task PricesMissingAtTheEnd_ComeFromTheNextSourceInTheSameCall_WhenTheFirstIsDead()
    {
        var first = AddSource(_first, _ => false);
        AddSource(_second);
        Seed(first, TradingDays(_start, _today.AddDays(-14)));

        await LoadChart();

        Assert.Equal([_first, _second], _requests);
        Assert.Contains(_quotes.All, q => q.Provider == _second && q.PriceTime.Date == MarketCalendar.LastMarketDay(_today));
    }

    private Task LoadChart(DateTime? start = null) => CreateSut().GetNativePriceSeriesAsync(_listing.Id, start ?? _start, _today, Ct);

    private (MarketDataProvider, decimal) PriceOn(DateTime day)
    {
        var quote = Assert.Single(_quotes.All, q => q.PriceTime.Date == day);
        return (quote.Provider, quote.Price);
    }

    private async Task<(MarketDataProvider, decimal)> PriceThatCountsOn(DateTime day)
    {
        var quote = (await CreateSut().GetNativePriceSeriesAsync(_listing.Id, day, day, Ct))[day];
        return (quote.Provider, quote.Price);
    }

    private InvestmentPriceProvider CreateSut(Mock<IMarketDataSymbolRepository>? symbols = null)
    {
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.Get(_listing.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_listing);
        symbols ??= new Mock<IMarketDataSymbolRepository>();
        symbols.Setup(x => x.GetByListing(_listing.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => _savedSymbols ?? [.. _listing.MarketDataSymbols]);
        symbols
            .Setup(x => x.RecordFetchResult(It.IsAny<long>(), It.IsAny<DateTimeOffset?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, DateTimeOffset? _, string? error, CancellationToken _) =>
            {
                var symbol = _listing.MarketDataSymbols.Single(x => x.Id == id);
                (symbol.LastError, symbol.UpdatedAt) = (error, DateTimeOffset.UtcNow);
                return true;
            });
        symbols
            .Setup(x => x.RecordPricesAsked(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback((long id, DateOnly from, DateTimeOffset at, CancellationToken _) =>
            {
                var symbol = _listing.MarketDataSymbols.Single(x => x.Id == id);
                (symbol.PricesAskedFrom, symbol.PricesAskedAt) = (from, at);
            })
            .Returns(Task.CompletedTask);
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetOrAdd(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Currency(1, "USD", "$"));
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string service, CancellationToken _) =>
            new ExternalServiceConfiguration { IsEnabled = service != _switchedOff?.ToString() });

        var cache = new MemoryCache(new MemoryCacheOptions());
        return new(
            listings.Object,
            _quotes,
            new PriceQuoteIngestionService(symbols.Object, _quotes, _source.Object, currencies.Object, config.Object, NullLogger<PriceQuoteIngestionService>.Instance, cache),
            currencies.Object,
            Mock.Of<ICurrencyExchangeService>(),
            cache,
            NullLogger<InvestmentPriceProvider>.Instance);
    }

    private MarketDataSymbol AddSource(MarketDataProvider provider, Func<DateTime, bool>? hasPrice = null)
    {
        _hasPrice[provider] = hasPrice ?? (_ => true);
        var symbol = new MarketDataSymbol { Id = (long)provider + 1, AssetListingId = _listing.Id, Provider = provider, Symbol = "TEST", IsEnabled = true };
        _listing.MarketDataSymbols.Add(symbol);
        return symbol;
    }

    private void Wait(TimeSpan time)
    {
        foreach (var symbol in _listing.MarketDataSymbols)
        {
            symbol.PricesAskedAt -= time;
            symbol.UpdatedAt -= time;
        }
    }

    private void Seed(MarketDataSymbol source, IEnumerable<DateTime> days)
    {
        foreach (var day in days) _quotes.Seed(Quote(day, source.Provider, source.Id, PriceQuoteType.EndOfDay));
    }

    private static PriceQuote Quote(DateTime day, MarketDataProvider provider, long? symbolId, PriceQuoteType type) => new()
    {
        AssetListingId = 10,
        MarketDataSymbolId = symbolId,
        Provider = provider,
        QuoteType = type,
        Price = _stored,
        Currency = "USD",
        PriceTime = new DateTimeOffset(day, TimeSpan.Zero)
    };

    private static IEnumerable<DateTime> TradingDays(DateTime start, DateTime end) =>
        Enumerable.Range(0, (end - start).Days + 1).Select(i => start.AddDays(i)).Where(MarketCalendar.IsMarketDay);
}