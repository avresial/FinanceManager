using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Alerts.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>A subscription whose price changes by more than 5%: detection, stored state, the forecast and the price alert together.</summary>
[Trait("Category", "Unit")]
public class SubscriptionPriceChangeTests
{
    private const int _userId = 7;
    private const int _pln = 0;
    private const int _usd = 1;

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly List<RecurringSubscription> _stored = [];
    private readonly Mock<IRecurringSubscriptionRepository> _subscriptions = new();
    private readonly FinancialAlert _alert = new(_userId, "Price", AlertType.SubscriptionPriceChange, AlertComparisonOperator.NotEqual, 0m);
    private DateTime _today = new(2026, 7, 29);

    public SubscriptionPriceChangeTests()
    {
        _subscriptions.Setup(x => x.GetAll(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _stored]);
        _subscriptions.Setup(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<RecurringSubscription> added, CancellationToken _) => _stored.AddRange(added))
            .Returns(Task.CompletedTask);
    }

    // ---- detection and the alert ----

    [Theory]
    [InlineData(46, 6)]
    [InlineData(34, -6)]
    [InlineData(80, 40)]
    [InlineData(20, -20)]
    public async Task TheFirstChargeAtANewPrice_IsOneSubscriptionAndTriggersThePriceAlert(decimal newPrice, decimal change)
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", newPrice, "2026-07-15");

        var outcome = await EvaluateAlert();
        var result = Assert.Single(await Get());

        Assert.True(outcome.IsTriggered);
        Assert.NotNull(outcome.TriggeredAt);
        Assert.Equal(change, outcome.CurrentValue);
        Assert.Equal((40m, newPrice, change > 0), (result.PreviousAmount, result.LastAmount, result.HasPriceIncrease));
        Assert.Equal([40m, 40m, 40m, newPrice], result.Charges.Select(x => x.Amount));
    }

    [Fact]
    public async Task CostsAndExpectedPayments_UseTheNewPriceFromItsFirstCharge()
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15");

        var forecast = Assert.Single(await GetForecast());
        var result = Assert.Single(await Get());

        Assert.Equal((46m, 552m, new DateTime(2026, 8, 15)), (result.MonthlyCost, result.AnnualCost, result.NextExpectedChargeDate));
        Assert.Equal((-46m, -46m, new DateTime(2026, 8, 15)), (forecast.MonthlyAmount, forecast.OccurrenceAmount, forecast.NextExpectedDate));
        Assert.Equal(result.PatternId, forecast.PatternId);
    }

    [Fact]
    public async Task ThePriceAlert_FiresOncePerPriceChange()
    {
        Charge("Streambox", 40m, "2026-03-15", "2026-04-15", "2026-05-15");
        Assert.False((await EvaluateAlertOn("2026-05-20")).IsTriggered);

        Charge("Streambox", 46m, "2026-06-15");
        Assert.NotNull((await EvaluateAlertOn("2026-06-16")).TriggeredAt);
        Assert.Null((await EvaluateAlertOn("2026-06-30")).TriggeredAt);

        Charge("Streambox", 46m, "2026-07-15");
        Assert.False((await EvaluateAlertOn("2026-07-16")).IsTriggered);

        Charge("Streambox", 52m, "2026-08-15");
        var second = await EvaluateAlertOn("2026-08-16");
        Assert.NotNull(second.TriggeredAt);
        Assert.Equal(6m, second.CurrentValue);
    }

    [Fact]
    public async Task ThePriceAlert_StaysQuiet_WhenOneOfTwoReportedChangesEnds()
    {
        Charge("Streambox", 40m, "2026-04-05", "2026-05-05", "2026-06-05");
        Charge("Gym", 100m, "2026-04-20", "2026-05-20", "2026-06-20");
        Charge("Streambox", 46m, "2026-07-05");
        Assert.NotNull((await EvaluateAlertOn("2026-07-06")).TriggeredAt);
        Charge("Gym", 120m, "2026-07-20");
        Assert.NotNull((await EvaluateAlertOn("2026-07-21")).TriggeredAt);

        Charge("Streambox", 46m, "2026-08-05");
        var gymOnly = await EvaluateAlertOn("2026-08-06");
        Assert.True(gymOnly.IsTriggered);
        Assert.Null(gymOnly.TriggeredAt);

        Charge("Gym", 140m, "2026-08-20");
        Assert.NotNull((await EvaluateAlertOn("2026-08-21")).TriggeredAt);
    }

    [Fact]
    public async Task AChangedSalary_IsNotJoined()
    {
        Charge("Example Employer", -5_000m, "2026-04-28", "2026-05-28", "2026-06-28");
        Charge("Example Employer", -5_600m, "2026-07-28");

        Assert.Equal(5_000m, Assert.Single(await Get()).LastAmount);
    }

    [Fact]
    public async Task APriceInAnotherCurrency_IsNotANewPrice()
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, _usd, "2026-07-15");

        Assert.Equal(40m, Assert.Single(await Get()).LastAmount);
    }

    // ---- stored state ----

    [Fact]
    public async Task AChangedPrice_KeepsTheIdAndTheChoices_OnEveryLaterRead()
    {
        Charge("Streambox", 40m, "2026-01-15", "2026-02-15", "2026-03-15");
        var id = Assert.Single(await GetOn("2026-03-20")).PatternId;
        (_stored[0].IsMuted, _stored[0].IsCancelled, _stored[0].IsFlaggedForReview) = (true, true, true);

        foreach (var (date, price) in new[]
        {
            ("2026-04-15", 46m), ("2026-05-15", 46m), ("2026-06-15", 46m), ("2026-07-15", 46m),
            ("2026-08-15", 52m), ("2026-09-15", 52m), ("2026-10-15", 52m), ("2026-11-15", 52m)
        })
        {
            Charge("Streambox", price, date);
            // Read twice: the second read meets the amount the first one stored.
            for (var read = 0; read < 2; read++)
            {
                var result = Assert.Single(await GetOn(date));

                Assert.Equal((id, price, price), (result.PatternId, result.LastAmount, result.MonthlyCost));
                Assert.True(result.IsMuted && result.IsCancelled && result.IsFlaggedForReview);
                Assert.Equal((id, price), (Assert.Single(_stored).Id, _stored[0].ReferenceAmount!.Value));
            }
        }
    }

    [Fact]
    public async Task ManyChargesAfterTheChange_WhenTheOldPriceLeftTheAnalysedHistory_TheIdStays()
    {
        Charge("Streambox", 40m, "2024-01-15", "2024-02-15", "2024-03-15");
        var id = Assert.Single(await GetOn("2024-03-20")).PatternId;

        for (var month = new DateTime(2024, 4, 15); month < new DateTime(2026, 10, 1); month = month.AddMonths(1))
        {
            Charge("Streambox", 46m, month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            _today = month.AddDays(1);
            Assert.Equal(id, Assert.Single(await Get()).PatternId);
        }

        Assert.Single(_stored);
    }

    [Fact]
    public async Task APriceThatReturnsToTheOldOne_IsASecondChangeOfTheSameSubscription()
    {
        Charge("Streambox", 40m, "2026-01-15", "2026-02-15", "2026-03-15");
        var id = Assert.Single(await GetOn("2026-03-20")).PatternId;
        Charge("Streambox", 20m, "2026-04-15", "2026-05-15");
        Assert.Equal((id, 20m), Assert.Single((await GetOn("2026-05-20")).Select(x => (x.PatternId, x.MonthlyCost))));

        Charge("Streambox", 40m, "2026-06-15");
        var result = Assert.Single(await GetOn("2026-06-20"));

        Assert.Equal((id, 20m, 40m, 40m, 6), (result.PatternId, result.PreviousAmount, result.LastAmount, result.MonthlyCost, result.Charges.Count));
        Assert.Single(_stored);
    }

    [Fact]
    public async Task AOneOffTakenForANewPrice_IsCorrectedByTheNextCharges_AndTheIdAndChoicesStay()
    {
        Charge("Streambox", 40m, "2026-01-15", "2026-02-15", "2026-03-15", "2026-04-15");
        var id = Assert.Single(await GetOn("2026-04-20")).PatternId;
        _stored[0].IsMuted = true;
        Charge("Streambox", 55m, "2026-05-16");
        Assert.Equal((id, 55m), Assert.Single((await GetOn("2026-05-17")).Select(x => (x.PatternId, x.LastAmount))));

        Charge("Streambox", 40m, "2026-05-18", "2026-06-15");
        var result = Assert.Single(await GetOn("2026-06-20"));

        Assert.Equal((id, 40m, 0m, true), (result.PatternId, result.LastAmount, result.PriceDelta, result.IsMuted));
        Assert.Equal((id, 40m), (Assert.Single(_stored).Id, _stored[0].ReferenceAmount!.Value));
    }

    [Fact]
    public async Task ThePriceAlert_NamesTheNewChange_NotALargerOneAlreadyReported()
    {
        Charge("Gym", 100m, "2026-04-05", "2026-05-05", "2026-06-05");
        Charge("Streambox", 40m, "2026-04-20", "2026-05-20", "2026-06-20");
        Charge("Gym", 120m, "2026-07-05");
        var first = await EvaluateAlertOn("2026-07-06");
        Assert.NotNull(first.TriggeredAt);
        Assert.Contains("Gym", first.Message);

        Charge("Streambox", 46m, "2026-07-20");
        var second = await EvaluateAlertOn("2026-07-21");

        Assert.NotNull(second.TriggeredAt);
        Assert.Equal((6m, "Streambox", "6.00"), (second.CurrentValue, second.Context["SubscriptionName"], second.Context["PriceDelta"]));
        Assert.Contains("Streambox", second.Message);
        Assert.DoesNotContain("Gym", second.Message);
        // Nothing is new any more, so the largest change is shown and the alert stays quiet.
        var third = await EvaluateAlertOn("2026-07-22");
        Assert.Null(third.TriggeredAt);
        Assert.Equal(20m, third.CurrentValue);
    }

    [Theory]
    [InlineData(46)]
    [InlineData(46.5)]
    public async Task AnEndedCancelledPlanAtTheNewPrice_KeepsItsRow_AndTheActivePlanIsNotCancelled(decimal newPrice)
    {
        Charge("Streambox", 46m, "2024-01-05", "2024-02-05", "2024-03-05");
        var endedId = Assert.Single(await GetOn("2024-03-10")).PatternId;
        _stored[0].IsCancelled = true;
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        var activeId = Assert.Single(await GetOn("2026-06-20")).PatternId;
        Assert.NotEqual(endedId, activeId);
        _stored.Single(x => x.Id == activeId).IsMuted = true;

        // Past the third charge, and past the point where the old price leaves the analysed history.
        for (var month = new DateTime(2026, 7, 15); month < new DateTime(2028, 12, 1); month = month.AddMonths(1))
        {
            Charge("Streambox", newPrice, month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            _today = month.AddDays(1);
            for (var read = 0; read < 2; read++)
            {
                var result = Assert.Single(await Get());
                Assert.Equal((activeId, newPrice, true, false), (result.PatternId, result.LastAmount, result.IsMuted, result.IsCancelled));
            }
        }

        Assert.Equal(2, _stored.Count);
        Assert.Equal((true, false), _stored.Where(x => x.Id == endedId).Select(x => (x.IsCancelled, x.IsMuted)).Single());
        Assert.Equal(2, _stored.Select(x => x.ReferenceAmount).Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoRowsFromBeforeThisRule_TheOneAtTheCurrentPriceKeepsTheSeries_AndTheOtherIsUntouched(bool olderRowFirst)
    {
        var (older, newer) = await StoreSplitSubscription();
        older.IsCancelled = true;
        if (!olderRowFirst) _stored.Reverse();
        Assert.Equal((newer.Id, false), Assert.Single((await GetForecast()).Select(x => (x.PatternId, x.IsCancelled))));

        for (var read = 0; read < 3; read++)
        {
            var result = Assert.Single(await Get());
            Assert.Equal((newer.Id, read > 0, false), (result.PatternId, result.IsMuted, result.IsCancelled));
            Assert.Equal((40m, true, false), (older.ReferenceAmount, older.IsCancelled, older.IsMuted));
            Assert.Equal(46m, newer.ReferenceAmount);
            Assert.Equal(2, _stored.Count);
            // What the user sets later stays as well.
            newer.IsMuted = true;
        }
    }

    [Fact]
    public async Task TwoRowsFromBeforeThisRule_TheNextPriceChangeFollowsTheNewerRow()
    {
        var (older, newer) = await StoreSplitSubscription();
        older.IsCancelled = true;
        newer.IsMuted = true;

        foreach (var date in new[] { "2026-08-15", "2026-09-15", "2026-10-15", "2026-11-15" })
        {
            Charge("Streambox", 52m, date);
            for (var read = 0; read < 2; read++)
            {
                var result = Assert.Single(await GetOn(date));
                Assert.Equal((newer.Id, 52m, true, false), (result.PatternId, result.LastAmount, result.IsMuted, result.IsCancelled));
            }
        }

        Assert.Equal([(older.Id, 40m, true), (newer.Id, 52m, false)], _stored.Select(x => (x.Id, x.ReferenceAmount!.Value, x.IsCancelled)));
    }

    [Fact]
    public async Task APriceFromLongAgoThatComesBack_KeepsTheRowMadeAtThatPrice()
    {
        Charge("Streambox", 46m, "2023-01-15", "2023-02-15", "2023-03-15");
        var id = Assert.Single(await GetOn("2023-03-20")).PatternId;
        _stored[0].IsMuted = true;
        for (var month = new DateTime(2023, 4, 15); month < new DateTime(2026, 1, 1); month = month.AddMonths(1))
        {
            Charge("Streambox", 40m, month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            _today = month.AddDays(1);
            await Get();
        }

        Charge("Streambox", 46m, "2026-01-15");
        for (var read = 0; read < 3; read++)
            Assert.Equal((id, true), Assert.Single((await GetOn("2026-01-16")).Select(x => (x.PatternId, x.IsMuted))));
        Assert.Single(_stored);
    }

    [Fact]
    public async Task ARowSavedWithoutCurrencyBeforeThisRule_FollowsThePriceChange()
    {
        var saved = Store("streambox", 40m, currency: null, muted: true);
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15");

        await Get();
        var result = Assert.Single(await Get());

        Assert.Equal((saved.Id, true), (result.PatternId, result.IsMuted));
        Assert.Equal((46m, "PLN"), (Assert.Single(_stored).ReferenceAmount!.Value, _stored[0].Currency));
    }

    [Fact]
    public async Task ANewPlanAtTheOldPrice_GetsItsOwnRow_AndTheChangedSubscriptionKeepsItsOwn()
    {
        Charge("Streambox", 40m, "2026-01-05", "2026-02-05", "2026-03-05");
        var id = Assert.Single(await GetOn("2026-03-10")).PatternId;
        Charge("Streambox", 60m, "2026-04-05", "2026-05-05", "2026-06-05", "2026-07-05");
        await GetOn("2026-04-06");
        _stored[0].IsCancelled = true;
        Store("streambox", 40m, "PLN");
        var second = _stored[1].Id;

        for (var read = 0; read < 2; read++)
        {
            var result = Assert.Single(await GetOn("2026-07-10"));
            Assert.Equal((id, true), (result.PatternId, result.IsCancelled));
            Assert.Equal([(id, 60m), (second, 40m)], _stored.Select(x => (x.Id, x.ReferenceAmount!.Value)));
        }
    }

    [Fact]
    public async Task TwoPlansAtOneMerchant_WhereOnlyOneChanges_KeepTheirOwnIdsAndChoices()
    {
        Charge("Example Store", 40m, "2026-04-05", "2026-05-05", "2026-06-05");
        Charge("Example Store", 70m, "2026-04-20", "2026-05-20", "2026-06-20", "2026-07-20");
        var before = (await GetOn("2026-06-25")).ToDictionary(x => x.LastAmount, x => x.PatternId);
        _stored.Single(x => x.ReferenceAmount == 70m).IsMuted = true;

        Charge("Example Store", 46m, "2026-07-05");
        var after = await GetOn("2026-07-25");

        Assert.Equal([(before[40m], 46m, 6m, false), (before[70m], 70m, 0m, true)],
            after.Select(x => (x.PatternId, x.LastAmount, x.PriceDelta, x.IsMuted)).OrderBy(x => x.LastAmount));
        Assert.Equal(2, _stored.Count);
    }

    [Fact]
    public async Task TheForecast_ChangesNoRow()
    {
        Store("streambox", 40m, "PLN");
        var saved = Store("streambox", 46m, "PLN");
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15");

        Assert.Equal(saved.Id, Assert.Single(await GetForecast()).PatternId);

        Assert.Equal([40m, 46m], _stored.Select(x => x.ReferenceAmount!.Value));
        _subscriptions.Verify(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private async Task<AlertEvaluationOutcome> EvaluateAlert()
    {
        var alerts = new Mock<IFinancialAlertRepository>();
        alerts.Setup(x => x.GetAlertsByUserId(_userId, It.IsAny<CancellationToken>())).ReturnsAsync([_alert]);
        var service = new FinancialAlertService(
            alerts.Object, _ledger, Mock.Of<ICurrencyRepository>(), CreateService(),
            new FinancialAlertEvaluator([new SubscriptionPriceChangeConditionEvaluator()]),
            new FakeDateTimeProvider(_today), NullLogger<FinancialAlertService>.Instance);
        return Assert.Single(await service.EvaluateAlertsAsync(_userId, TestContext.Current.CancellationToken));
    }

    private RecurringTransactionDetectorService CreateService() =>
        new(_ledger, _subscriptions.Object, Mock.Of<ICurrencyExchangeService>(MockBehavior.Strict), Mock.Of<IExchangeRateRepository>(MockBehavior.Strict), new FakeDateTimeProvider(_today));

    private Task<AlertEvaluationOutcome> EvaluateAlertOn(string today)
    {
        _today = Date(today);
        return EvaluateAlert();
    }

    private Task<List<RecurringTransactionResult>> GetOn(string today)
    {
        _today = Date(today);
        return Get();
    }

    private Task<List<RecurringTransactionResult>> Get() =>
        CreateService().GetRecurringTransactions(_userId, TestContext.Current.CancellationToken);

    private Task<List<RecurringCashFlow>> GetForecast() =>
        CreateService().GetRecurringCashFlows(_userId, _today, TestContext.Current.CancellationToken);

    // As the two rows were left when a price change still split the subscription, with the ids they got then.
    private async Task<(RecurringSubscription Older, RecurringSubscription Newer)> StoreSplitSubscription()
    {
        Charge("Streambox", 46m, "2026-05-15", "2026-06-15", "2026-07-15");
        await GetOn("2026-07-20");
        var newer = Assert.Single(_stored);
        _stored.Clear();
        Charge("Streambox", 40m, "2026-02-15", "2026-03-15", "2026-04-15");
        await GetOn("2026-04-20");
        var older = Assert.Single(_stored);
        _stored.Add(newer);
        Assert.Equal((40m, 46m), (older.ReferenceAmount, newer.ReferenceAmount));
        _today = Date("2026-07-29");
        return (older, newer);
    }

    private RecurringSubscription Store(string key, decimal amount, string? currency, bool muted = false, bool flagged = false)
    {
        var subscription = new RecurringSubscription
        {
            UserId = _userId,
            MerchantKey = key,
            Currency = currency,
            Name = "Streambox",
            ReferenceAmount = amount,
            IsMuted = muted,
            IsFlaggedForReview = flagged
        };
        _stored.Add(subscription);
        return subscription;
    }

    private void Charge(string merchant, decimal amount, params string[] dates) => Charge(merchant, amount, _pln, dates);

    private void Charge(string merchant, decimal amount, int currencyId, params string[] dates)
    {
        foreach (var date in dates)
            _ledger.Add(currencyId, Date(date), -amount, [], merchant, merchant);
    }

    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}