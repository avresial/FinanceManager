using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Moq;
using static FinanceManager.Domain.Transactions.Investments.Repositories.IInvestmentTransactionRepository;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Trait("Category", "Unit")]
public sealed class InvestmentBenchmarkServiceTests : IDisposable
{
    private const int _userId = 7;
    private const long _benchmarkId = 42;
    private static readonly Currency _usd = new(1, "USD", "$");

    private readonly Mock<IInvestmentTransactionRepository> _transactions = new();
    private readonly Mock<IInvestmentPriceProvider> _prices = new();
    private readonly Mock<IInflationIndexProvider> _inflation = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly TestClock _clock = new();
    private readonly MemoryCache _cache;
    private long _nextId;

    public InvestmentBenchmarkServiceTests() => _cache = new(new MemoryCacheOptions { Clock = _clock });

    [Theory]
    [InlineData(null)]
    [InlineData(_benchmarkId)]
    public async Task ADay_HasTheSameValueInEveryRangeThatContainsIt(long? benchmarkId)
    {
        // Purchases, a partial sale, a full exit and a second holding, while levels move every month.
        Trades(Buy(1, "2023-01-14", 10m, 100m, fee: 5m), Buy(1, "2023-08-01", 5m, 130m), Sell(1, "2024-03-10", 6m, 170m),
            Buy(2, "2024-05-20", 3m, 50m), Sell(1, "2024-11-05", 9m, 180m));
        Inflation(new(2022, 1, 1), 36, month => 100m + month * month / 10m);
        Prices("USD", new(2022, 12, 1), day => 50m + day % 17);
        var full = await ReadAsync(benchmarkId, "2023-01-01", "2024-12-31");

        foreach (var (start, end) in new[] { ("2024-01-01", "2024-12-31"), ("2024-12-01", "2024-12-31"), ("2023-08-15", "2024-04-20"), ("2024-11-30", "2024-11-30") })
        {
            var range = await ReadAsync(benchmarkId, start, end);
            Assert.Equal((Date(end) - Date(start)).Days + 1, range.Count);
            Assert.All(range, point => Assert.Equal(full[point.Key], point.Value));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(_benchmarkId)]
    public async Task ARangeOpening_CountsTheMoneyPaidAndNotTheGainsMadeBeforeIt(long? benchmarkId)
    {
        // 10,000 paid two years earlier, 5% more expensive since. What the holding is worth plays no part.
        Trades(Buy(1, "2022-12-01", 100m, 100m));
        Inflation(new(2021, 12, 1), 40, month => month <= 12 ? 100m : 105m);
        Prices("USD", new(2022, 11, 1), day => day <= 31 ? 100m : 105m);

        var series = await ReadAsync(benchmarkId, "2024-12-01", "2024-12-31");

        Assert.All(series.Values, value => Assert.Equal(10_500m, value, 6));
        _prices.Verify(x => x.GetNativePriceSeriesAsync(1, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        _prices.Verify(x => x.GetPricePerUnitSeriesAsync(It.IsAny<long>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(_benchmarkId)]
    public async Task WithAnUnchangedLevel_ItEqualsTheCapitalLineEveryDay(long? benchmarkId)
    {
        Trades(Buy(1, "2024-01-03", 10m, 100m, fee: 3m), Buy(2, "2024-01-10", 7m, 33m, currency: "PLN"), Sell(1, "2024-02-01", 3m, 300m),
            Sell(1, "2024-02-15", 7m, 10m), Sell(2, "2024-02-20", 7m, 40m), Buy(1, "2024-03-01", 1m, 77m));
        Inflation(new(2022, 1, 1), 40, _ => 137m);
        Prices("USD", new(2023, 12, 1), _ => 137m);
        Rates(_ => 0.25m);

        var series = await ReadAsync(benchmarkId, "2024-01-01", "2024-03-31");
        var capital = await CreateCapital().GetCapitalSeriesAsync(_userId, _usd, Date("2024-01-01"), Date("2024-03-31"), TestContext.Current.CancellationToken);

        Assert.Equal(capital.Keys, series.Keys);
        Assert.All(series, point => Assert.Equal(capital[point.Key], point.Value, 10));
        Assert.Equal(0m, series[Date("2024-02-25")]);
    }

    [Fact]
    public async Task WithRisingPrices_ItNeverFallsBelowCapital()
    {
        Trades(Buy(1, "2023-01-03", 10m, 100m), Buy(2, "2023-05-10", 7m, 33m), Sell(1, "2023-09-01", 3m, 300m), Buy(1, "2024-01-03", 4m, 200m),
            Sell(2, "2024-02-01", 7m, 10m), Sell(1, "2024-06-01", 5m, 10m));
        Inflation(new(2022, 1, 1), 36, month => 100m + month);

        var series = await ReadAsync(null, "2023-01-01", "2024-12-31");
        var capital = await CreateCapital().GetCapitalSeriesAsync(_userId, _usd, Date("2023-01-01"), Date("2024-12-31"), TestContext.Current.CancellationToken);

        Assert.All(series, point => Assert.True(point.Value >= capital[point.Key], $"{point.Key:d}: {point.Value} < {capital[point.Key]}"));
        Assert.True(series[Date("2024-12-31")] > capital[Date("2024-12-31")]);
    }

    [Fact]
    public async Task ASale_RemovesTheShareOfItsOwnHoldingWhateverItSoldFor()
    {
        // Prices double after the first purchase, so the second holding enters at the higher level.
        Trades(Buy(1, "2024-01-01", 10m, 100m), Buy(2, "2024-02-01", 10m, 100m), Sell(1, "2024-02-02", 5m, 999m));
        Inflation(new(2022, 1, 1), 40, month => month < 25 ? 100m : 200m);

        var series = await ReadAsync(null, "2024-02-01", "2024-02-02");

        Assert.Equal(3_000m, series[Date("2024-02-01")]);
        Assert.Equal(2_000m, series[Date("2024-02-02")]); // Half of the first holding's 2,000, none of the second.
    }

    [Fact]
    public async Task TheListingOverload_CountsOnlyThoseListings()
    {
        Trades(Buy(1, "2024-01-01", 10m, 100m), Buy(2, "2024-01-01", 10m, 7m));
        Inflation(new(2022, 1, 1), 40, _ => 100m);

        var series = await CreateSut().GetBenchmarkSeriesAsync(null, _userId, _usd, Date("2024-01-01"), Date("2024-01-05"), new HashSet<long> { 2 },
            TestContext.Current.CancellationToken);

        Assert.All(series.Values.Values, value => Assert.Equal(70m, value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(12)]
    public async Task SteadyInflation_RisesInAStraightLineThroughUnpublishedMonths(int unpublishedMonths)
    {
        var start = new DateTime(2025, 1, 1);
        Trades(Buy(1, "2025-01-01", 100m, 100m));
        // 5% over the year at a constant pace, published only as one level per month.
        Inflation(start.AddMonths(-12), 25 - unpublishedMonths, month => 100m + 5m * (start.AddMonths(month - 12) - start).Days / 365m);

        var series = await ReadAsync(null, "2025-01-01", "2026-01-01");

        Assert.Equal(366, series.Count);
        Assert.All(series, point => Assert.Equal(10_000m + 500m * (point.Key - start).Days / 365m, point.Value, 6));
    }

    [Fact]
    public async Task UnpublishedMonths_GrowAtTheAverageOfTheLastTwelveInEveryRange()
    {
        Trades(Buy(1, "2026-11-01", 10m, 107.3m));
        // November is the last published month.
        Inflation(new Dictionary<DateTime, decimal>
        {
            [new(2025, 10, 1)] = 50m, // Older than twelve months, so it must not count.
            [new(2025, 11, 1)] = 100m,
            [new(2026, 10, 1)] = 110m, // The latest month alone would point down.
            [new(2026, 11, 1)] = 107.3m,
        });

        var month = await ReadAsync(null, "2026-12-01", "2026-12-31");
        var longer = await ReadAsync(null, "2026-11-01", "2027-02-15");

        // 7.3 points in 365 days is 0.02 a day: 107.9 on the 1st, 30 days after the last level, and 108.5 on the 31st.
        Assert.Equal(1_079m, month[Date("2026-12-01")], 6);
        Assert.Equal(1_085m, month[Date("2026-12-31")], 6);
        Assert.All(month, point => Assert.Equal(longer[point.Key], point.Value));
    }

    [Fact]
    public async Task WithoutAFullYearOfInflation_TheLastPublishedLevelStands()
    {
        Trades(Buy(1, "2026-11-01", 10m, 100m));
        // One month's change says nothing about the pace of a year.
        Inflation(new Dictionary<DateTime, decimal> { [new(2026, 10, 1)] = 100m, [new(2026, 11, 1)] = 102m });

        var series = await ReadAsync(null, "2026-11-01", "2026-12-31");

        Assert.All(series.Values, value => Assert.Equal(1_000m, value, 6));
    }

    [Fact]
    public async Task InflationIsReadFromTheFirstPurchaseUpToToday_WhateverTheRange()
    {
        Trades(Buy(1, "2023-03-05", 10m, 100m));
        Inflation(new(2022, 1, 1), 60, _ => 100m);

        await ReadAsync(null, "2024-02-01", "2024-02-28");

        _inflation.Verify(x => x.GetIndexSeriesAsync(Date("2023-03-05"), It.Is<DateTime>(end => end >= DateTime.UtcNow.Date.AddDays(-1)), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("2024-02-01", InvestmentBenchmarkService.InflationHistoryTooShort)]
    [InlineData(null, InvestmentBenchmarkService.InflationMissing)]
    public async Task InflationThatDoesNotReachTheFirstPurchase_GivesNoValuesAndTheReason(string? firstMonth, string reason)
    {
        Trades(Buy(1, "2024-01-15", 10m, 100m));
        Inflation(firstMonth is null ? [] : new Dictionary<DateTime, decimal> { [Date(firstMonth)] = 100m });

        AssertUnavailable(reason, await ReadSeriesAsync(null, "2024-06-01", "2024-06-30"));
    }

    [Fact]
    public async Task PricesThatDoNotReachTheFirstPurchase_GiveNoValuesAndAreNotDownloadedAgain()
    {
        Trades(Buy(1, "2022-01-05", 10m, 100m), Buy(1, "2024-01-05", 10m, 100m));
        Prices("USD", new(2023, 6, 1), _ => 50m);

        AssertUnavailable(InvestmentBenchmarkService.PriceHistoryTooShort, await ReadSeriesAsync(_benchmarkId, "2024-06-01", "2024-06-30"));
        AssertUnavailable(InvestmentBenchmarkService.PriceHistoryTooShort, await ReadSeriesAsync(_benchmarkId, "2022-01-01", "2024-06-30"));

        _prices.Verify(x => x.GetNativePriceSeriesAsync(_benchmarkId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnInstrumentWithoutPrices_SaysSo()
    {
        Trades(Buy(1, "2024-01-05", 10m, 100m));
        _prices.Setup(x => x.GetNativePriceSeriesAsync(_benchmarkId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, PriceQuote>());

        AssertUnavailable(InvestmentBenchmarkService.PricesMissing, await ReadSeriesAsync(_benchmarkId, "2024-06-01", "2024-06-30"));
    }

    [Fact]
    public async Task AnInstrumentQuotedInAnotherCurrency_IsConvertedOnThePurchaseDateAndEachShownDay()
    {
        // Bought on a Saturday: Friday's rate stands for it. The price never changes, the currency gains 10% later on.
        Trades(Buy(1, "2024-01-06", 10m, 100m));
        Prices("PLN", new(2024, 1, 2), _ => 40m);
        Rates(day => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? null : day < Date("2024-06-01") ? 0.20m : 0.22m);

        var series = await ReadAsync(_benchmarkId, "2024-06-08", "2024-06-30"); // Opens on a Saturday as well.

        Assert.All(series.Values, value => Assert.Equal(1_100m, value, 6));
        // The months between the purchase and the range are not requested.
        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.Is<DateTime>(d => d < Date("2024-06-01")), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RatesOfPurchasesCloseTogether_AreReadInOneGo()
    {
        // Eight days apart, the closed days before each purchase touch the one before; nine days apart they do not.
        Trades(Buy(1, "2024-01-05", 10m, 100m), Buy(1, "2024-01-13", 10m, 100m), Buy(1, "2024-01-21", 10m, 100m), Buy(1, "2024-01-30", 10m, 100m));
        Prices("PLN", new(2024, 1, 2), _ => 40m);
        Rates(day => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? null : day < Date("2024-06-01") ? 0.20m : 0.22m);

        var series = await ReadAsync(_benchmarkId, "2024-06-03", "2024-06-30");

        Assert.All(series.Values, value => Assert.Equal(4_400m, value, 6));
        VerifyRange("2023-12-29", "2024-01-21"); // From a week before the first of them.
        VerifyRange("2024-06-03", "2024-06-30");
        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), Date("2024-01-30"), It.IsAny<CancellationToken>()), Times.Once);
        _exchange.VerifyNoOtherCalls();

        void VerifyRange(string start, string end) => _exchange.Verify(
            x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), Date(start), Date(end), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnInstrumentWithoutAnExchangeRateOnThePurchaseDate_SaysSo()
    {
        Trades(Buy(1, "2024-01-05", 10m, 100m));
        Prices("PLN", new(2023, 12, 1), _ => 40m);
        Rates(day => day < Date("2024-06-01") ? null : 0.22m);

        AssertUnavailable(InvestmentBenchmarkService.ExchangeRateMissing, await ReadSeriesAsync(_benchmarkId, "2024-06-01", "2024-06-30"));
    }

    [Fact]
    public async Task TodayWithoutAPublishedRate_UsesTodaysPriceAtTheLatestRateInEveryRange()
    {
        var today = DateTime.UtcNow.Date;
        Trades(Buy(1, $"{today.AddDays(-400):yyyy-MM-dd}", 10m, 100m));
        Prices("PLN", today.AddDays(-420), day => day == 420 ? 60m : 40m); // Up by half today.
        Rates(day => day == today ? null : day < today.AddDays(-100) ? 0.20m : 0.22m);

        var oneDay = await ReadAsync(_benchmarkId, $"{today:yyyy-MM-dd}", $"{today:yyyy-MM-dd}");
        var month = await ReadAsync(_benchmarkId, $"{today.AddDays(-30):yyyy-MM-dd}", $"{today:yyyy-MM-dd}");

        Assert.Equal(1_650m, oneDay[today], 6); // 1,000 × 60/40 × 0.22/0.20
        Assert.Equal(oneDay[today], month[today]);
        // A single lookup would remember that today's rate was missing.
        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), today, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AShownDayWithoutARateForAWeek_IsLeftOutInEveryRange()
    {
        // The last rate before the gap is from 1 June and stands until the 8th; the next one comes on the 11th.
        Trades(Buy(1, "2024-01-05", 10m, 100m));
        Prices("PLN", new(2023, 12, 1), _ => 40m);
        Rates(day => day > Date("2024-06-01") && day < Date("2024-06-11") ? null : 0.20m);
        DateTime[] missing = [Date("2024-06-09"), Date("2024-06-10")];

        var month = await ReadAsync(_benchmarkId, "2024-06-01", "2024-06-30");

        Assert.Equal(28, month.Count);
        Assert.All(missing, day => Assert.DoesNotContain(day, month.Keys));
        foreach (var (start, end) in new[] { ("2024-06-05", "2024-06-08"), ("2024-06-08", "2024-06-12") })
        {
            var range = await ReadAsync(_benchmarkId, start, end);
            Assert.Equal(month.Where(point => point.Key >= Date(start) && point.Key <= Date(end)), range);
        }
        AssertUnavailable(InvestmentBenchmarkService.ExchangeRateMissing, await ReadSeriesAsync(_benchmarkId, "2024-06-09", "2024-06-10"));
    }

    [Fact]
    public async Task TheRatesOfPastPurchases_AreReadWithTheRequestsCancellationToken()
    {
        Trades(Buy(1, "2024-01-05", 10m, 100m, currency: "PLN"));
        Inflation(new(2022, 1, 1), 40, _ => 100m);
        Rates(_ => 0.25m);

        await ReadAsync(null, "2024-06-01", "2024-06-30");

        _exchange.Verify(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), Date("2024-01-05"), Date("2024-06-30"), TestContext.Current.CancellationToken), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHistoryThatLookedTooShort_IsReadAgain_AfterAFewMinutesOrAManualPrice(bool manualPriceSaved)
    {
        // The older prices could not be downloaded the first time, only the recent ones were there.
        Trades(Buy(1, "2024-01-05", 10m, 100m));
        Prices("USD", new(2024, 6, 1), _ => 50m);
        AssertUnavailable(InvestmentBenchmarkService.PriceHistoryTooShort, await ReadSeriesAsync(_benchmarkId, "2024-06-01", "2024-06-30"));
        Prices("USD", new(2023, 12, 1), _ => 50m);

        if (manualPriceSaved) ListingPriceVersion.Renew(_cache, _benchmarkId);
        else _clock.UtcNow += TimeSpan.FromMinutes(6);

        Assert.Equal(1_000m, (await ReadAsync(_benchmarkId, "2024-06-01", "2024-06-30"))[Date("2024-06-30")]);
    }

    [Fact]
    public async Task WithoutPurchases_ThereIsNothingToExplain()
    {
        Trades();

        var series = await ReadSeriesAsync(null, "2024-01-01", "2024-01-02");

        Assert.Empty(series.Values);
        Assert.Null(series.UnavailableReason);
        _inflation.VerifyNoOtherCalls();
    }

    public void Dispose() => _cache.Dispose();

    private InvestmentCapitalSeriesService CreateCapital() => new(_transactions.Object, _exchange.Object);

    private InvestmentBenchmarkService CreateSut() =>
        new(_transactions.Object, CreateCapital(), _prices.Object, _exchange.Object, _inflation.Object, _cache);

    private Task<InvestmentBenchmarkSeries> ReadSeriesAsync(long? benchmarkId, string start, string end) =>
        CreateSut().GetBenchmarkSeriesAsync(benchmarkId, _userId, _usd, Date(start), Date(end), TestContext.Current.CancellationToken);

    private async Task<IReadOnlyDictionary<DateTime, decimal>> ReadAsync(long? benchmarkId, string start, string end)
    {
        var series = await ReadSeriesAsync(benchmarkId, start, end);
        Assert.Null(series.UnavailableReason);
        return series.Values;
    }

    private static void AssertUnavailable(string reason, InvestmentBenchmarkSeries series)
    {
        Assert.Equal(reason, series.UnavailableReason);
        Assert.Empty(series.Values);
    }

    private static DateTime Date(string date) => DateOnly.ParseExact(date, "yyyy-MM-dd").ToDateTime(TimeOnly.MinValue);

    private UserCapitalFlowInput Buy(long listingId, string date, decimal quantity, decimal price, decimal? fee = null, string currency = "USD") =>
        new(++_nextId, listingId, DateOnly.FromDateTime(Date(date)), InvestmentTransactionType.Buy, quantity, price, fee, currency);

    private UserCapitalFlowInput Sell(long listingId, string date, decimal quantity, decimal price) =>
        new(++_nextId, listingId, DateOnly.FromDateTime(Date(date)), InvestmentTransactionType.Sell, quantity, price, null, "USD");

    private void Trades(params UserCapitalFlowInput[] trades) =>
        _transactions.Setup(x => x.GetCapitalFlowInputsByUser(_userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long _, DateOnly until, CancellationToken _) => [.. trades.Where(trade => trade.TradeDate <= until)]);

    private void Inflation(DateTime firstMonth, int months, Func<int, decimal> level) =>
        Inflation(Enumerable.Range(0, months).ToDictionary(firstMonth.AddMonths, level));

    // Like Eurostat, answers with the published months from well before the start to the month after the end.
    private void Inflation(Dictionary<DateTime, decimal> published) =>
        _inflation.Setup(x => x.GetIndexSeriesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime start, DateTime end, CancellationToken _) => published
                .Where(month => month.Key >= start.AddMonths(-15) && month.Key <= end.AddMonths(1)).ToDictionary());

    // The benchmark listing's daily prices from its first quote on; the argument counts the days since then.
    private void Prices(string currency, DateTime firstQuote, Func<int, decimal> price) =>
        _prices.Setup(x => x.GetNativePriceSeriesAsync(_benchmarkId, It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((long _, DateTime start, DateTime end, CancellationToken _) => Enumerable.Range(0, (end - start).Days + 1)
                .Select(day => start.AddDays(day)).Where(day => day >= firstQuote)
                .ToDictionary(day => day, day => new PriceQuote { Price = price((day - firstQuote).Days), Currency = currency }));

    private void Rates(Func<DateTime, decimal?> rate)
    {
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>())).ReturnsAsync((Currency _, Currency _, DateTime day) => rate(day));
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime day, CancellationToken _) => rate(day));
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end) => Range(start, end));
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end, CancellationToken _) => Range(start, end));

        List<(DateTime, decimal?)> Range(DateTime start, DateTime end) =>
            [.. Enumerable.Range(0, (end - start).Days + 1).Select(day => (start.AddDays(day), rate(start.AddDays(day))))];
    }

    private sealed class TestClock : ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }
}