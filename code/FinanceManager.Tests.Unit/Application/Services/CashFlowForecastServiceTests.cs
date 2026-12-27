using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.CashFlowForecast;
using FinanceManager.Application.MoneyFlow.NetWorth;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.Labels.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class CashFlowForecastServiceTests
{
    private static readonly Currency _eur = new(2, "EUR", "€");
    private static readonly Currency _gbx = new(3, "GBX", "p");
    private static readonly DateTime _today = new(2026, 9, 16);
    private static readonly DateTime _historyStart = new(2026, 8, 17);

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<IExchangeRateRepository> _storedRates = new();
    private readonly Dictionary<(string From, string To), List<(DateTime Date, decimal? Value)>> _rates = [];
    private readonly List<(string From, string To)> _rateRequests = [];
    private readonly Mock<ICurrencyExchangeService> _currencyExchange = new();
    private readonly Mock<IRecurringTransactionDetectorService> _recurring = new();
    private readonly FakeDateTimeProvider _clock = new(new DateTime(2026, 9, 16));
    private readonly CashFlowForecastService _service;

    // A primary constructor cannot be used because its body initializes _service from the fixture mocks.
    public CashFlowForecastServiceTests()
    {
        _currencyExchange
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .Returns((Currency from, Currency to, DateTime start, DateTime end) => Rates(from, to, start, end));
        _currencyExchange
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((Currency from, Currency to, DateTime start, DateTime end, CancellationToken _) => Rates(from, to, start, end));
        _currencyExchange
            .Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ExchangeRateLookupLimit>(), It.IsAny<CancellationToken>()))
            .Returns((Currency from, Currency to, DateTime start, DateTime end, ExchangeRateLookupLimit _, CancellationToken _) => Rates(from, to, start, end));
        _service = new CashFlowForecastService(
            _ledger, _recurring.Object, _currencyExchange.Object, _storedRates.Object,
            CurrencyBalanceServiceTests.CreateCurrencyRepository(DefaultCurrency.PLN, DefaultCurrency.USD, _eur, _gbx),
            new MoneyFlowRateCache(_currencyExchange.Object), _clock, NullLogger<CashFlowForecastService>.Instance);
    }

    [Fact]
    public async Task GetForecast_ProjectsRecurringIncomeExpensesAndSubscriptions()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        SetupFlows(
            Flow("Salary", 500m, new DateTime(2026, 9, 20), RecurringCadence.Monthly),
            Flow("Rent", -200m, new DateTime(2026, 9, 18), RecurringCadence.Monthly),
            Flow("Streaming subscription", -25m, new DateTime(2026, 9, 17), RecurringCadence.Monthly));

        var result = await _service.GetForecast(7, DefaultCurrency.PLN, CashFlowForecastHorizons.ThirtyDays, TestContext.Current.CancellationToken);

        Assert.True(result.HasForecastableActivity);
        Assert.Equal(31, result.ForecastSeries.Count);
        Assert.Equal(3, result.ExpectedTransactions.Count);
        Assert.Equal(975m, ValueOn(result, new DateTime(2026, 9, 17)));
        Assert.Equal(775m, ValueOn(result, new DateTime(2026, 9, 18)));
        Assert.Equal(1275m, ValueOn(result, new DateTime(2026, 9, 20)));
    }

    [Fact]
    public async Task GetForecast_ConvertsEachCurrencysBalanceAndPayments()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 100m);
        SetRate("EUR", "PLN", (_historyStart, 4m));
        SetupFlows(
            Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "EUR"),
            Flow("Salary", 50m, new DateTime(2026, 9, 21), RecurringCadence.Monthly, currency: "EUR"),
            Flow("Rentals", -30m, new DateTime(2026, 9, 22), RecurringCadence.Monthly));

        var result = await GetForecast(DefaultCurrency.PLN);

        Assert.Equal(1400m, result.HistoricalSeries[^1].Value);
        Assert.Equal(1400m, result.ForecastSeries[0].Value);
        Assert.Equal([-40m, 200m, -30m], result.ExpectedTransactions.Select(x => x.Amount));
        Assert.Equal(1530m, result.ForecastSeries[^1].Value);
        Assert.Empty(result.SkippedCurrencies);
    }

    [Fact]
    public async Task GetForecast_HistoryUsesTheRateOfEachDay_AndPaymentsTheLatestKnownOne()
    {
        _ledger.Add(_eur.Id, new DateTime(2026, 8, 1), 100m);
        // Nothing is published after 14 September, so that rate is carried to today.
        SetRate("EUR", "PLN", (_historyStart, 4m), (new(2026, 9, 1), 4.1m), (new(2026, 9, 14), 4.2m));
        SetupFlows(Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "EUR"));

        var result = await GetForecast(DefaultCurrency.PLN);

        Assert.Equal(400m, HistoricalValueOn(result, new(2026, 8, 31)));
        Assert.Equal(410m, HistoricalValueOn(result, new(2026, 9, 13)));
        Assert.Equal(420m, HistoricalValueOn(result, _today));
        Assert.Equal(-42m, Assert.Single(result.ExpectedTransactions).Amount);
    }

    [Fact]
    public async Task GetForecast_StartsFromTheSameCashAsNetWorth()
    {
        AddCash(new DateTime(2026, 9, 10), 1000.01m);
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 33.33m).Add(_gbx.Id, new DateTime(2026, 9, 11), 777m);
        SetRate("EUR", "PLN", (_historyStart, 4.2567m));
        SetRate("GBP", "PLN", (_historyStart, 4.9871m));
        SetupFlows();
        var investments = new Mock<IInvestmentValuationService>();
        investments
            .Setup(x => x.GetUserBalanceSeriesAsync(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<DateTime, TimeSeriesModel>());
        var bonds = new Mock<IBondDetailsRepository>();
        bonds.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var netWorth = new NetWorthService(
            _ledger, new InMemoryOwnerLedger(), new BondDashboardContext(bonds.Object), investments.Object,
            CurrencyBalanceServiceTests.CreateCurrencyRepository(DefaultCurrency.PLN, _eur, _gbx),
            new MoneyFlowRateCache(_currencyExchange.Object), NullLogger<NetWorthService>.Instance);

        var result = await GetForecast(DefaultCurrency.PLN);
        var expected = await netWorth.GetNetWorthSeries(7, DefaultCurrency.PLN, _historyStart, _clock.UtcNow, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1180.64m, result.ForecastSeries[0].Value);
        Assert.Equal(expected.Single(x => x.DateTime == _today).Value, result.ForecastSeries[0].Value);
    }

    [Fact]
    public async Task GetForecast_ForeignSubscriptionThatGetsMoreExpensive_UsesTheNewPriceConverted()
    {
        foreach (var month in new[] { 6, 7, 8 }) _ledger.Add(_eur.Id, new DateTime(2026, month, 10), -10m, [], "Cloudbox", "Cloudbox");
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), -12m, [], "Cloudbox", "Cloudbox");
        SetRate("EUR", "PLN", (_historyStart, 4m));
        var subscriptions = new Mock<IRecurringSubscriptionRepository>();
        subscriptions.Setup(x => x.GetAll(7, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var detector = new RecurringTransactionDetectorService(
            _ledger, subscriptions.Object, _currencyExchange.Object, _storedRates.Object, _clock);
        _recurring
            .Setup(x => x.GetRecurringCashFlows(7, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((int userId, DateTime asOf, CancellationToken ct) => detector.GetRecurringCashFlows(userId, asOf, ct));

        var result = await GetForecast(DefaultCurrency.PLN);

        var payment = Assert.Single(result.ExpectedTransactions);
        Assert.Equal((new DateTime(2026, 10, 10), -48m), (payment.Date, payment.Amount));
        Assert.Equal(-168m, result.ForecastSeries[0].Value);
        Assert.Equal(-216m, result.ForecastSeries[^1].Value);
    }

    [Fact]
    public async Task GetForecast_WithoutAnyPln_ConvertsEverythingIntoTheDisplayCurrency()
    {
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 100m);
        SetRate("EUR", "USD", (_historyStart, 1.1m));
        SetupFlows(Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "EUR"));

        var result = await GetForecast(DefaultCurrency.USD);

        Assert.Equal(110m, result.ForecastSeries[0].Value);
        Assert.Equal(-11m, Assert.Single(result.ExpectedTransactions).Amount);
        Assert.All(_rateRequests, request => Assert.Equal(("EUR", "USD"), request));
    }

    [Fact]
    public async Task GetForecast_WithEveryAmountInTheDisplayCurrency_AsksForNoRate()
    {
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 100m);
        SetupFlows(
            Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "EUR"),
            // Not shown, so its currency needs no rate and is not named.
            Flow("Muted", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, isMuted: true, currency: "USD"),
            Flow("Yearly", -10m, new DateTime(2027, 5, 20), RecurringCadence.Annual, currency: "USD"));

        var result = await GetForecast(_eur);

        Assert.Equal(90m, result.ForecastSeries[^1].Value);
        Assert.Empty(result.SkippedCurrencies);
        Assert.Empty(_rateRequests);
        _storedRates.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetForecast_WithoutARate_LeavesOnlyThatCurrencyOutAndNamesIt()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 100m);
        SetupFlows(
            Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "USD"),
            Flow("Rentals", -30m, new DateTime(2026, 9, 22), RecurringCadence.Monthly));

        var result = await GetForecast(DefaultCurrency.PLN);

        Assert.Equal(["EUR", "USD"], result.SkippedCurrencies);
        Assert.Equal(1000m, result.ForecastSeries[0].Value);
        Assert.Equal("Rentals", Assert.Single(result.ExpectedTransactions).Description);
        Assert.Equal(970m, result.ForecastSeries[^1].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetForecast_WithOnlyAnOldStoredRate_UsesItForAPaymentUnlessTheBalanceIsLeftOut(bool holdsEur)
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        if (holdsEur) _ledger.Add(_eur.Id, new DateTime(2026, 9, 10), 100m);
        var old = new DateTime(2026, 5, 4);
        _storedRates.Setup(x => x.GetLatestDate("EUR", "PLN", It.IsAny<CancellationToken>())).ReturnsAsync(old);
        _storedRates.Setup(x => x.Get("EUR", "PLN", old, It.IsAny<CancellationToken>())).ReturnsAsync(4m);
        SetupFlows(Flow("Cloudbox", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "EUR"));

        var result = await GetForecast(DefaultCurrency.PLN);

        Assert.Equal(1000m, result.ForecastSeries[0].Value);
        Assert.Equal(holdsEur ? [] : [-40m], result.ExpectedTransactions.Select(x => x.Amount));
        Assert.Equal(holdsEur ? ["EUR"] : [], result.SkippedCurrencies);
    }

    [Fact]
    public async Task GetForecast_ConvertsMinorUnitsThroughTheirMajorCurrency()
    {
        _ledger.Add(_gbx.Id, new DateTime(2026, 9, 10), 1000m);
        SetRate("GBP", "PLN", (_historyStart, 5m));
        SetRate("PLN", "GBP", (_historyStart, 0.2m));
        SetupFlows(
            Flow("Cloudbox", -333m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: "GBX"),
            Flow("Rentals", -10m, new DateTime(2026, 9, 21), RecurringCadence.Monthly));

        var inPln = await GetForecast(DefaultCurrency.PLN);
        var inPence = await GetForecast(_gbx);

        Assert.Equal(50m, inPln.ForecastSeries[0].Value);
        // Converted first, then rounded: 3.33 GBP at 5 is 16.65.
        Assert.Equal([-16.65m, -10m], inPln.ExpectedTransactions.Select(x => x.Amount));
        Assert.Equal(1000m, inPence.ForecastSeries[0].Value);
        Assert.Equal([-333m, -200m], inPence.ExpectedTransactions.Select(x => x.Amount));
    }

    [Fact]
    public async Task GetForecast_LeavesOutAmountsWithoutAKnownCurrency()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        _ledger.Add(99, new DateTime(2026, 9, 10), 100m);
        SetupFlows(Flow("Unknown", -10m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, currency: ""));

        var result = await GetForecast(DefaultCurrency.PLN);

        Assert.All(result.ForecastSeries, point => Assert.Equal(1000m, point.Value));
        Assert.Empty(result.ExpectedTransactions);
        Assert.Empty(result.SkippedCurrencies);
        Assert.Empty(_rateRequests);
    }

    [Fact]
    public async Task GetForecast_ExcludesMutedAndCancelledPatterns()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        SetupFlows(
            Flow("Active", -100m, new DateTime(2026, 9, 20), RecurringCadence.Monthly),
            Flow("Muted", -50m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, isMuted: true),
            Flow("Cancelled", -25m, new DateTime(2026, 9, 20), RecurringCadence.Monthly, isCancelled: true));

        var result = await _service.GetForecast(7, DefaultCurrency.PLN, CashFlowForecastHorizons.ThirtyDays, TestContext.Current.CancellationToken);

        var transaction = Assert.Single(result.ExpectedTransactions);
        Assert.Equal("Active", transaction.Description);
        Assert.Equal(-100m, transaction.Amount);
        Assert.Equal(900m, ValueOn(result, new DateTime(2026, 9, 20)));
    }

    [Fact]
    public async Task GetForecast_WithNoForecastableActivity_ReturnsExplicitStateAndFlatProjection()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        SetupFlows();

        var result = await _service.GetForecast(7, DefaultCurrency.PLN, CashFlowForecastHorizons.SixtyDays, TestContext.Current.CancellationToken);

        Assert.False(result.HasForecastableActivity);
        Assert.Empty(result.ExpectedTransactions);
        Assert.Equal(61, result.ForecastSeries.Count);
        Assert.All(result.ForecastSeries, point => Assert.Equal(1000m, point.Value));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, 1)]
    [InlineData(12, 0, 0)]
    [InlineData(23, 59, 59)]
    public async Task GetForecast_IncludesEntriesThroughCurrentUtcInstant(int hour, int minute, int second)
    {
        var now = new DateTimeOffset(2026, 9, 16, hour, minute, second, TimeSpan.Zero).UtcDateTime;
        _clock.SetUtcNow(now);
        // Balances are the running sum of the changes: 900, 1000, then 634 at the instant itself; the entry a tick later is not known yet.
        AddCash(now.Date.AddDays(-1).AddTicks(-1), 900m);
        AddCash(now.Date.AddTicks(-1), 100m);
        AddCash(now, -366m);
        AddCash(now.AddTicks(1), 9365m);
        SetupFlows();

        var result = await _service.GetForecast(7, DefaultCurrency.PLN, 30, TestContext.Current.CancellationToken);

        Assert.Equal(now.Date, result.AsOfDate);
        Assert.Equal(1000m, HistoricalValueOn(result, now.Date.AddDays(-1)));
        Assert.Equal(634m, result.HistoricalSeries[^1].Value);
        Assert.Equal(634m, result.ForecastSeries[0].Value);
    }

    [Fact]
    public async Task GetForecast_RefreshAfterBackdatedEntry_UpdatesCurrentBalanceOnNoEntryDay()
    {
        _clock.SetUtcNow(new DateTime(2026, 9, 16, 12, 0, 0, DateTimeKind.Utc));
        AddCash(_clock.UtcNow.AddDays(-2), 1000m);
        SetupFlows();
        var before = await _service.GetForecast(7, DefaultCurrency.PLN, 30, TestContext.Current.CancellationToken);

        AddCash(_clock.UtcNow.AddDays(-1), -366m);
        var after = await _service.GetForecast(7, DefaultCurrency.PLN, 30, TestContext.Current.CancellationToken);

        Assert.Equal(1000m, before.ForecastSeries[0].Value);
        Assert.Equal(634m, after.ForecastSeries[0].Value);
        Assert.Equal(after.HistoricalSeries[^1].Value, after.ForecastSeries[0].Value);
    }

    [Fact]
    public async Task GetForecast_RejectsUnsupportedHorizon()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.GetForecast(7, DefaultCurrency.PLN, 45, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetForecast_PoolsEveryOwnedCashEntry()
    {
        // Entries are pooled per owner, so loan cash counts like any other entry.
        _ledger.Add(DefaultCurrency.PLN.Id, new DateTime(2026, 9, 10), 1000m, [], "cash")
            .Add(DefaultCurrency.PLN.Id, new DateTime(2026, 9, 10), 500m, [], "loan")
            .Add(DefaultCurrency.PLN.Id, new DateTime(2026, 9, 11), -200m);
        SetupFlows();

        var result = await _service.GetForecast(7, DefaultCurrency.PLN, CashFlowForecastHorizons.ThirtyDays, TestContext.Current.CancellationToken);

        Assert.Equal(1500m, HistoricalValueOn(result, new DateTime(2026, 9, 10)));
        Assert.Equal(1300m, HistoricalValueOn(result, new DateTime(2026, 9, 16)));
    }

    [Fact]
    public async Task GetForecast_WithoutAnyEntries_ReturnsFlatZeroHistory_ForGuestOwner()
    {
        _recurring.Setup(x => x.GetRecurringCashFlows(-3, It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var result = await _service.GetForecast(-3, DefaultCurrency.PLN, CashFlowForecastHorizons.ThirtyDays, TestContext.Current.CancellationToken);

        Assert.Equal(31, result.HistoricalSeries.Count);
        Assert.All(result.HistoricalSeries, point => Assert.Equal(0m, point.Value));
    }

    [Fact]
    public async Task GetForecast_ValuesBalancesAndRecurringFlowsInRequestedCurrency()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        SetupFlows(Flow("Salary", 100m, new DateTime(2026, 9, 20), RecurringCadence.Monthly));
        SetRate("PLN", "USD", (_historyStart, 0.25m));

        var result = await _service.GetForecast(
            7,
            DefaultCurrency.USD,
            CashFlowForecastHorizons.ThirtyDays,
            TestContext.Current.CancellationToken);

        Assert.Equal(250m, HistoricalValueOn(result, new DateTime(2026, 9, 16)));
        Assert.Equal(25m, Assert.Single(result.ExpectedTransactions).Amount);
        Assert.Equal(275m, ValueOn(result, new DateTime(2026, 9, 20)));
    }

    [Fact]
    public async Task GetForecast_PassesCapturedAsOfDateToRecurringDetector()
    {
        AddCash(new DateTime(2026, 9, 10), 1000m);
        SetupFlows();

        await _service.GetForecast(
            7,
            DefaultCurrency.PLN,
            CashFlowForecastHorizons.ThirtyDays,
            TestContext.Current.CancellationToken);

        _recurring.Verify(
            x => x.GetRecurringCashFlows(7, _clock.UtcNow.Date, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private Task<CashFlowForecast> GetForecast(Currency currency) =>
        _service.GetForecast(7, currency, CashFlowForecastHorizons.ThirtyDays, TestContext.Current.CancellationToken);

    private void SetRate(string from, string to, params (DateTime Date, decimal? Value)[] rates) => _rates[(from, to)] = [.. rates];

    private Task<List<(DateTime Date, decimal? Value)>> Rates(Currency from, Currency to, DateTime start, DateTime end)
    {
        _rateRequests.Add((from.ShortName, to.ShortName));
        return Task.FromResult(_rates.GetValueOrDefault((from.ShortName, to.ShortName), []).Where(x => x.Date >= start && x.Date <= end).ToList());
    }

    private void AddCash(DateTime date, decimal valueChange) => _ledger.Add(DefaultCurrency.PLN.Id, date, valueChange);

    private void SetupFlows(params RecurringCashFlow[] flows) =>
        _recurring
            .Setup(x => x.GetRecurringCashFlows(
                7,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(flows.ToList());

    private static RecurringCashFlow Flow(
        string name,
        decimal amount,
        DateTime nextExpectedDate,
        RecurringCadence cadence,
        bool isMuted = false,
        bool isCancelled = false,
        string currency = "PLN") =>
        new()
        {
            Name = name,
            MonthlyAmount = amount,
            OccurrenceAmount = amount,
            Currency = currency,
            Cadence = cadence,
            NextExpectedDate = nextExpectedDate,
            IsMuted = isMuted,
            IsCancelled = isCancelled
        };

    private static decimal ValueOn(CashFlowForecast forecast, DateTime date) =>
        forecast.ForecastSeries.Single(point => point.DateTime.Date == date.Date).Value;

    private static decimal HistoricalValueOn(CashFlowForecast forecast, DateTime date) =>
        forecast.HistoricalSeries.Single(point => point.DateTime.Date == date.Date).Value;
}