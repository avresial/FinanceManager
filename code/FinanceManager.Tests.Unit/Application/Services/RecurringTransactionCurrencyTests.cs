using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Alerts.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>Recurring payments in several currencies: detection, conversion, stored state and the forecast.</summary>
[Trait("Category", "Unit")]
public class RecurringTransactionCurrencyTests
{
    private const int _userId = 7;
    private const int _pln = 0;
    private const int _usd = 1;
    private const int _eur = 2;
    private static readonly DateTime _today = new(2026, 7, 29);

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly List<RecurringSubscription> _stored = [];
    private readonly Mock<IRecurringSubscriptionRepository> _subscriptions = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly List<(string From, string To, DateTime Start, DateTime End)> _rateRequests = [];
    private readonly Dictionary<string, List<(DateTime Date, decimal? Value)>> _rates = [];

    public RecurringTransactionCurrencyTests()
    {
        _subscriptions.Setup(x => x.GetAll(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _stored]);
        _subscriptions.Setup(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<RecurringSubscription> added, CancellationToken _) => _stored.AddRange(added))
            .Returns(Task.CompletedTask);
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ExchangeRateLookupLimit>(), It.IsAny<CancellationToken>()))
            .Returns((Currency from, Currency to, DateTime start, DateTime end, ExchangeRateLookupLimit _, CancellationToken _) =>
            {
                _rateRequests.Add((from.ShortName, to.ShortName, start, end));
                return Task.FromResult(_rates.GetValueOrDefault(from.ShortName, []).Where(x => x.Date >= start && x.Date <= end).ToList());
            });
    }

    // ---- detection ----

    [Fact]
    public async Task SimilarPaymentsToOneMerchantInTwoCurrencies_AreTwoSubscriptions()
    {
        AddMonthly("Cloudbox", -40m, _pln, day: 5);
        AddMonthly("Cloudbox", -40m, _usd, day: 5);

        var results = await Get();

        Assert.Equal(["PLN", "USD"], results.Select(x => x.Currency).Order());
        Assert.All(results, x =>
        {
            Assert.Equal(40m, x.LastAmount);
            Assert.All(x.Charges, charge => Assert.Equal((40m, x.Currency), (charge.Amount, charge.Currency)));
            Assert.Null(x.Original);
        });
        Assert.Equal(2, results.Select(x => x.PatternId).Distinct().Count());
        Assert.Equal([("cloudbox", "PLN"), ("cloudbox", "USD")], _stored.Select(x => (x.MerchantKey, x.Currency!)).Order());
    }

    // ---- conversion ----

    [Fact]
    public async Task PaymentsInTheRequestedCurrency_StayAsTheyAreAndAskForNoRate()
    {
        AddMonthly("Streambox", -40m, _pln);
        var original = Assert.Single(await Get());

        var converted = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.Equivalent(original, converted, strict: true);
        Assert.Null(converted.Original);
        Assert.Empty(_rateRequests);
    }

    [Fact]
    public async Task ACharge_UsesTheRateOfItsDay_AndEverythingElseTheLatestKnownRate()
    {
        AddMonthly("Cloudbox", -10m, _usd, day: 15);
        // 15 June is priced on its day. Nothing is published after 20 July, so that rate is the latest known one.
        SetRates("USD", (new(2026, 5, 15), 3.8m), (new(2026, 6, 15), 3.9m), (new(2026, 7, 15), 4m), (new(2026, 7, 20), 4.2m));

        var result = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.Equal("PLN", result.Currency);
        Assert.Equal(
            [
                new RecurringCharge(new(2026, 5, 15), 38m, "PLN", 10m),
                new RecurringCharge(new(2026, 6, 15), 39m, "PLN", 10m),
                new RecurringCharge(new(2026, 7, 15), 40m, "PLN", 10m)
            ],
            result.Charges);
        Assert.Equal((42m, 42m, 504m), (result.LastAmount, result.MonthlyCost, result.AnnualCost));
        Assert.Equal(new RecurringOriginalAmounts("USD", 10m, 10m), result.Original);
    }

    [Fact]
    public async Task AFirstChargeOnAWeekend_UsesTheRatePublishedBeforeIt()
    {
        // 16 May 2026 is a Saturday.
        AddMonthly("Cloudbox", -10m, _usd, day: 16);
        SetRates("USD", (new(2026, 5, 15), 3.5m), (new(2026, 5, 18), 3.9m));

        var result = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.Equal(35m, result.Charges[0].Amount);
        Assert.Equal(39m, result.Charges[1].Amount);
    }

    [Fact]
    public async Task AMovingRateWithAFixedPrice_IsNoPriceIncrease()
    {
        AddMonthly("Cloudbox", -10m, _usd, day: 15);
        SetRates("USD", (new(2026, 5, 15), 3m), (new(2026, 6, 15), 4m), (new(2026, 7, 15), 5m));

        var result = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.Equal([30m, 40m, 50m], result.Charges.Select(x => x.Amount));
        Assert.Equal(0m, result.PriceDelta);
        Assert.False(result.HasPriceIncrease);
    }

    [Fact]
    public async Task APriceIncreaseUnderAFallingRate_IsFoundAndConvertedAtOneRate()
    {
        Add("Cloudbox", -10m, _usd, new(2026, 5, 15), new(2026, 6, 15));
        Add("Cloudbox", -10.50m, _usd, new DateTime(2026, 7, 15));
        SetRates("USD", (new(2026, 5, 15), 6m), (new(2026, 7, 15), 4m));

        var result = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.True(result.HasPriceIncrease);
        Assert.Equal((42m, 40m, 2m), (result.LastAmount, result.PreviousAmount, result.PriceDelta));
    }

    [Fact]
    public async Task AMissingRate_LeavesThatSubscriptionInItsCurrencyAndConvertsTheOthers()
    {
        AddMonthly("Cloudbox", -10m, _usd);
        AddMonthly("Streambox", -20m, _eur);
        SetRates("EUR", (new(2026, 5, 9), 4m));

        var results = await Get(DefaultCurrency.PLN);

        var withoutRate = results.Single(x => x.Name == "Cloudbox");
        Assert.Equal(("USD", 10m), (withoutRate.Currency, withoutRate.LastAmount));
        Assert.Null(withoutRate.Original);
        Assert.All(withoutRate.Charges, x => Assert.Equal((10m, "USD"), (x.Amount, x.Currency)));
        Assert.Equal(("PLN", 80m), (results.Single(x => x.Name == "Streambox").Currency, results.Single(x => x.Name == "Streambox").LastAmount));
    }

    [Fact]
    public async Task AChargeFromBeforeTheFirstKnownRate_KeepsItsCurrency()
    {
        AddMonthly("Cloudbox", -10m, _usd, day: 15);
        SetRates("USD", (new(2026, 6, 1), 4m));

        var result = Assert.Single(await Get(DefaultCurrency.PLN));

        Assert.Equal(new RecurringCharge(new(2026, 5, 15), 10m, "USD"), result.Charges[0]);
        Assert.Equal(new RecurringCharge(new(2026, 6, 15), 40m, "PLN", 10m), result.Charges[1]);
    }

    [Fact]
    public async Task Rates_AreLoadedOncePerCurrency()
    {
        AddMonthly("Cloudbox", -10m, _usd, day: 15);
        AddMonthly("Musicbox", -30m, _usd, day: 3);
        AddMonthly("Salary", 900m, _usd, day: 1);
        AddMonthly("Streambox", -20m, _eur);
        AddMonthly("Rentals", -900m, _pln);

        await Get(DefaultCurrency.PLN);

        Assert.Equal(["EUR", "USD"], _rateRequests.Select(x => x.From).Order());
        Assert.All(_rateRequests, x => Assert.Equal(_today, x.End));
        Assert.Equal(new DateTime(2026, 4, 24), _rateRequests.Single(x => x.From == "USD").Start);
    }

    [Fact]
    public async Task AMinorUnitTarget_IsConvertedThroughItsMajorCurrency()
    {
        AddMonthly("Cloudbox", -10m, _usd);
        SetRates("USD", (new(2026, 5, 9), 0.8m));

        var result = Assert.Single(await Get(new Currency(9, "GBX", "p")));

        Assert.Equal("GBP", Assert.Single(_rateRequests).To);
        Assert.Equal(("GBX", 800m), (result.Currency, result.LastAmount));
    }

    // ---- alerts ----

    [Theory]
    [InlineData(-10, false)]
    [InlineData(-10.50, true)]
    public async Task APriceAlert_IgnoresAMovingRateAndStillSeesARealPriceChange(decimal lastAmount, bool triggers)
    {
        Add("Cloudbox", -10m, _usd, new(2026, 5, 15), new(2026, 6, 15));
        Add("Cloudbox", lastAmount, _usd, new DateTime(2026, 7, 15));
        SetRates("USD", (new(2026, 5, 15), 3m), (new(2026, 6, 15), 4m), (new(2026, 7, 15), 5m));
        // The page shows the same subscription with three different amounts.
        Assert.Equal(3, Assert.Single(await Get(DefaultCurrency.PLN)).Charges.Select(x => x.Amount).Distinct().Count());
        _rateRequests.Clear();
        var alert = new FinancialAlert(_userId, "Price", AlertType.SubscriptionPriceChange, AlertComparisonOperator.NotEqual, 0m);
        var alerts = new Mock<IFinancialAlertRepository>();
        alerts.Setup(x => x.GetAlertsByUserId(_userId, It.IsAny<CancellationToken>())).ReturnsAsync([alert]);
        var service = new FinancialAlertService(
            alerts.Object, _ledger, Mock.Of<ICurrencyRepository>(), CreateService(),
            new FinancialAlertEvaluator([new SubscriptionPriceChangeConditionEvaluator()]),
            new FakeDateTimeProvider(_today), NullLogger<FinancialAlertService>.Instance);

        var outcome = Assert.Single(await service.EvaluateAlertsAsync(_userId, TestContext.Current.CancellationToken));

        Assert.Equal((triggers, triggers ? 0.50m : 0m), (outcome.IsTriggered, outcome.CurrentValue));
        Assert.Empty(_rateRequests);
    }

    // ---- stored state ----

    [Fact]
    public async Task ASubscriptionSavedWithoutACurrency_KeepsItsIdAndStateAndGetsTheCurrency()
    {
        var saved = Store("cloudbox", 10m, muted: true, cancelled: true, flagged: true);
        AddMonthly("Cloudbox", -10m, _usd);

        var result = Assert.Single(await Get());

        Assert.Equal((saved.Id, true, true, true), (result.PatternId, result.IsMuted, result.IsCancelled, result.IsFlaggedForReview));
        Assert.Equal(("cloudbox", "USD"), Assert.Single(_stored.Select(x => (x.MerchantKey, x.Currency))));
    }

    [Fact]
    public async Task ASubscriptionThatCoveredTwoCurrencies_PassesItsStateToBothAndItsIdToTheOlderOne()
    {
        var saved = Store("cloudbox", 10m, muted: true, flagged: true);
        Add("Cloudbox", -10m, _pln, new(2026, 5, 9), new(2026, 6, 9), new(2026, 7, 9));
        Add("Cloudbox", -10m, _usd, new(2026, 4, 9), new(2026, 5, 9), new(2026, 6, 9), new(2026, 7, 9));

        var results = await Get();

        Assert.Equal("USD", results.Single(x => x.PatternId == saved.Id).Currency);
        Assert.All(results, x => Assert.True(x.IsMuted && x.IsFlaggedForReview && !x.IsCancelled));
        Assert.Equal(2, _stored.Count);
    }

    [Fact]
    public async Task MutingOneCurrency_LeavesTheOtherActiveOnLaterVisits()
    {
        AddMonthly("Cloudbox", -10m, _pln);
        AddMonthly("Cloudbox", -10m, _usd);
        var ids = (await Get()).ToDictionary(x => x.Currency, x => x.PatternId);
        _stored.Single(x => x.Id == ids["USD"]).IsMuted = true;
        _stored.Reverse();

        var results = await Get();

        Assert.Equal(ids, results.ToDictionary(x => x.Currency, x => x.PatternId));
        Assert.Equal("USD", Assert.Single(results, x => x.IsMuted).Currency);
        Assert.Equal(2, _stored.Count);
    }

    [Fact]
    public async Task ACancelledSubscriptionInOneCurrency_DoesNotCancelALaterOneInAnother()
    {
        Store("cloudbox", 10m, cancelled: true, currency: "PLN");
        AddMonthly("Cloudbox", -10m, _usd);

        Assert.False(Assert.Single(await Get()).IsCancelled);
        Assert.Equal(2, _stored.Count);
    }

    [Fact]
    public async Task ASubscriptionSavedWithoutAnAmount_KeepsItsStateWhenItsPaymentsSplitByCurrency()
    {
        Store("cloudbox", null, muted: true);
        AddMonthly("Cloudbox", -10m, _pln);
        AddMonthly("Cloudbox", -10m, _usd);

        Assert.All(await Get(), x => Assert.True(x.IsMuted));
    }

    [Fact]
    public async Task AMerchantNameOfTheMaximumLength_KeepsMatchingItsSubscription()
    {
        var merchant = new string('a', 300);
        AddMonthly(merchant, -10m, _pln);
        AddMonthly(merchant, -10m, _usd);
        var ids = (await Get()).ToDictionary(x => x.Currency, x => x.PatternId);
        _stored.Single(x => x.Currency == "USD").IsMuted = true;

        var results = await Get();

        Assert.Equal(ids, results.ToDictionary(x => x.Currency, x => x.PatternId));
        Assert.Equal("USD", Assert.Single(results, x => x.IsMuted).Currency);
        Assert.All(_stored, x => Assert.Equal(merchant, x.MerchantKey));
        Assert.Equal(2, _stored.Count);
    }

    // ---- forecast ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheForecast_KeepsEachSeriesInItsCurrency_BeforeAndAfterThePageStoredThem(bool pageVisited)
    {
        AddMonthly("Cloudbox", -10m, _pln);
        AddMonthly("Cloudbox", -10m, _usd);
        AddMonthly("Streambox", -20m, _eur, day: 12);
        AddMonthly("Salary", 900m, _usd, day: 1);
        if (pageVisited) await Get();
        var stored = _stored.ToList();

        var flows = await GetForecast();

        Assert.Equal(
            [
                ("Salary", 900m, 900m, "USD", new DateTime(2026, 8, 1)),
                ("Cloudbox", -10m, -10m, "PLN", new DateTime(2026, 8, 9)),
                ("Cloudbox", -10m, -10m, "USD", new DateTime(2026, 8, 9)),
                ("Streambox", -20m, -20m, "EUR", new DateTime(2026, 8, 12))
            ],
            flows.Select(x => (x.Name, x.MonthlyAmount, x.OccurrenceAmount, x.Currency, x.NextExpectedDate)));
        Assert.All(flows, x => Assert.False(x.IsMuted || x.IsCancelled));
        Assert.Equal(stored, _stored);
        Assert.Empty(_rateRequests);
        // The forecast and the page name the same subscriptions by the same ids.
        var expenseIds = flows.Where(x => x.OccurrenceAmount < 0).Select(x => x.PatternId).Order().ToList();
        Assert.Equal(expenseIds, (await Get()).Where(x => !x.IsIncome).Select(x => x.PatternId).Order());
    }

    [Fact]
    public async Task TheForecast_KeepsTheIdAndStateOfAStoredSubscription()
    {
        AddMonthly("Cloudbox", -10m, _usd);
        var before = Assert.Single(await GetForecast());
        await Get();
        Assert.Single(_stored).IsCancelled = true;

        var after = Assert.Single(await GetForecast());

        Assert.Equal(before.PatternId, after.PatternId);
        Assert.True(after.IsCancelled);
    }

    [Fact]
    public async Task TheForecast_LeavesOutOnlyTheMutedCurrency_AlsoWhenTheAmountsAreNearlyEqual()
    {
        AddMonthly("Cloudbox", -10m, _pln);
        AddMonthly("Cloudbox", -10.40m, _usd);
        await Get();
        _stored.Single(x => x.Currency == "PLN").IsMuted = true;

        var flows = await GetForecast();

        Assert.Equal([(-10.40m, false), (-10m, true)], flows.Select(x => (x.OccurrenceAmount, x.IsMuted)).Order());
    }

    [Fact]
    public async Task TheForecast_ReadsASubscriptionSavedWithoutACurrencyAndLeavesTheRowAsItIs()
    {
        var saved = Store("cloudbox", 10m, muted: true);
        AddMonthly("Cloudbox", -10m, _pln);
        AddMonthly("Cloudbox", -10m, _usd);

        var flows = await GetForecast();

        Assert.Equal(2, flows.Count);
        Assert.All(flows, x => Assert.True(x.IsMuted));
        Assert.Same(saved, Assert.Single(_stored));
        Assert.Null(saved.Currency);
        _subscriptions.Verify(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private RecurringTransactionDetectorService CreateService() =>
        new(_ledger, _subscriptions.Object, _exchange.Object, Mock.Of<IExchangeRateRepository>(), new FakeDateTimeProvider(_today));

    private Task<List<RecurringCashFlow>> GetForecast() =>
        CreateService().GetRecurringCashFlows(_userId, _today, TestContext.Current.CancellationToken);

    private Task<List<RecurringTransactionResult>> Get() =>
        CreateService().GetRecurringTransactions(_userId, TestContext.Current.CancellationToken);

    private Task<List<RecurringTransactionResult>> Get(Currency currency) =>
        CreateService().GetRecurringTransactions(_userId, currency, cancellationToken: TestContext.Current.CancellationToken);

    private void AddMonthly(string merchant, decimal amount, int currencyId, int day = 9) =>
        Add(merchant, amount, currencyId, new(2026, 5, day), new(2026, 6, day), new(2026, 7, day));

    private void Add(string merchant, decimal amount, int currencyId, params DateTime[] dates)
    {
        foreach (var date in dates)
            _ledger.Add(currencyId, date, amount, [], merchant, merchant);
    }

    private void SetRates(string currency, params (DateTime Date, decimal? Value)[] rates) => _rates[currency] = [.. rates];

    private RecurringSubscription Store(string key, decimal? amount, bool muted = false, bool cancelled = false, bool flagged = false, string? currency = null)
    {
        var subscription = new RecurringSubscription
        {
            UserId = _userId,
            MerchantKey = key,
            Currency = currency,
            Name = "Cloudbox",
            ReferenceAmount = amount,
            IsMuted = muted,
            IsCancelled = cancelled,
            IsFlaggedForReview = flagged
        };
        _stored.Add(subscription);
        return subscription;
    }
}