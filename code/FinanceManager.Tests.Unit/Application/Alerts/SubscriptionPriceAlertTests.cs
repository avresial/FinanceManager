using FinanceManager.Application.Alerts.Models;
using FinanceManager.Application.Alerts.Services;
using FinanceManager.Application.Alerts.Services.Conditions;
using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Alerts.Commands;
using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Alerts.Models;
using FinanceManager.Domain.Alerts.Repositories;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Tests.Unit.Application.Services;
using FinanceManager.Tests.Unit.Shared.Time;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Application.Alerts;

/// <summary>When a subscription price alert fires: what it has checked before decides which price change is new.</summary>
[Trait("Category", "Unit")]
public class SubscriptionPriceAlertTests
{
    private const int _userId = 7;
    private const int _usd = 1;

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly List<RecurringSubscription> _stored = [];
    private readonly Mock<IRecurringSubscriptionRepository> _subscriptions = new();
    private readonly Mock<IFinancialAlertRepository> _alerts = new();
    private FinancialAlert _alert = NewAlert();

    public SubscriptionPriceAlertTests()
    {
        _subscriptions.Setup(x => x.GetAll(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _stored]);
        _subscriptions.Setup(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<RecurringSubscription> added, CancellationToken _) => _stored.AddRange(added))
            .Returns(Task.CompletedTask);
        _alerts.Setup(x => x.GetAlertsByUserId(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => [_alert]);
        _alerts.Setup(x => x.GetById(_userId, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => _alert);
    }

    // ---- several payments in one import ----

    [Theory]
    [InlineData("2026-10-16")]
    // By now the subscription is overdue and no longer listed.
    [InlineData("2026-12-19")]
    public async Task AnImportWithSeveralPaymentsAtTheNewPrice_FiresOnce(string lastCheckBeforeTheImport)
    {
        Charge("Streambox", 40m, "2026-07-15", "2026-08-15", "2026-09-15", "2026-10-15");
        Assert.False((await EvaluateOn("2026-10-16")).IsTriggered);
        Assert.False((await EvaluateOn(lastCheckBeforeTheImport)).IsTriggered);

        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        AssertFired(await EvaluateOn("2026-12-20"), "Streambox", 40m, 46m);

        // It stays visible until the next payment, without firing again.
        AssertAlreadyReported(await EvaluateOn("2026-12-20"), 6m);
        AssertAlreadyReported(await EvaluateOn("2027-01-10"), 6m);
        for (var month = 1; month <= 12; month++)
        {
            Charge("Streambox", 46m, $"2027-{month:00}-15");
            Assert.False((await EvaluateOn($"2027-{month:00}-16")).IsTriggered);
            Assert.False((await EvaluateOn($"2027-{month:00}-28")).IsTriggered);
        }
    }

    [Fact]
    public async Task PaymentsImportedMonthsLate_StillFire()
    {
        Charge("Streambox", 40m, "2026-01-15", "2026-02-15", "2026-03-15");
        await EvaluateOn("2026-03-16");

        Charge("Streambox", 46m, "2026-04-15", "2026-05-15", "2026-06-15", "2026-07-15", "2026-08-15", "2026-09-15");

        AssertFired(await EvaluateOn("2026-10-05"), "Streambox", 40m, 46m);
        AssertAlreadyReported(await EvaluateOn("2026-10-06"), 6m);
    }

    [Fact]
    public async Task EachSubscriptionHasItsOwnLastCheckedPayment()
    {
        Charge("Streambox", 40m, "2026-07-15", "2026-08-15", "2026-09-15", "2026-10-15");
        Charge("Example Gym", 100m, "2026-07-20", "2026-08-20", "2026-09-20", "2026-10-20", "2026-11-20");
        await EvaluateOn("2026-11-21");

        // Older than what was already checked for the other subscription.
        Charge("Streambox", 46m, "2026-11-15");
        Charge("Streambox", 46m, "2026-12-15");

        AssertFired(await EvaluateOn("2026-12-16"), "Streambox", 40m, 46m);
    }

    [Fact]
    public async Task ADecrease_FiresOnce_ForAnAlertThatMatchesIt()
    {
        await CheckedAt40();
        Charge("Streambox", 34m, "2026-11-15", "2026-12-15");

        AssertFired(await EvaluateOn("2026-12-16"), "Streambox", 40m, 34m);
        AssertAlreadyReported(await EvaluateOn("2026-12-17"), -6m);
    }

    [Fact]
    public async Task ADecrease_DoesNotFire_ForAnAlertOnIncreases()
    {
        _alert = NewAlert(AlertComparisonOperator.GreaterThan);
        await CheckedAt40();
        Charge("Streambox", 34m, "2026-11-15", "2026-12-15");

        Assert.False((await EvaluateOn("2026-12-16")).IsTriggered);
        Assert.False((await EvaluateOn("2026-12-17")).IsTriggered);
    }

    [Theory]
    [InlineData(46, 46, 52, 52, 52)]
    [InlineData(46, 46, 46, 52, 52)]
    [InlineData(46, 46, 46, 46, 52)]
    public async Task TwoPriceChangesInOneImport_FireOnce_WithTheWholeChange(params int[] prices)
    {
        Charge("Streambox", 40m, "2026-02-15", "2026-03-15", "2026-04-15", "2026-05-15", "2026-06-15");
        await EvaluateOn("2026-06-16");

        for (var i = 0; i < prices.Length; i++) Charge("Streambox", prices[i], $"2026-{7 + i:00}-15");

        AssertFired(await EvaluateOn("2026-11-16"), "Streambox", 40m, 52m);
        AssertAlreadyReported(await EvaluateOn("2026-11-17"), 12m);
        Charge("Streambox", 52m, "2026-12-15");
        Assert.False((await EvaluateOn("2026-12-16")).IsTriggered);
    }

    [Theory]
    [InlineData("2026-09-15")]
    [InlineData("2026-09-15", "2026-10-15")]
    public async Task APriceThatWentUpAndBackInOneImport_IsNoChange(params string[] datesAtTheOldPrice)
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        await EvaluateOn("2026-06-16");

        Charge("Streambox", 46m, "2026-07-15", "2026-08-15");
        Charge("Streambox", 40m, datesAtTheOldPrice);

        Assert.False((await EvaluateOn("2026-10-16")).IsTriggered);
        Assert.False((await EvaluateOn("2026-10-17")).IsTriggered);
    }

    [Fact]
    public async Task PriceChangesInSeparateImports_FireSeparately()
    {
        await CheckedAt40();
        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        AssertFired(await EvaluateOn("2026-12-16"), "Streambox", 40m, 46m);

        Charge("Streambox", 52m, "2027-01-15", "2027-02-15");
        AssertFired(await EvaluateOn("2027-02-16"), "Streambox", 46m, 52m);
        AssertAlreadyReported(await EvaluateOn("2027-02-17"), 6m);
    }

    [Fact]
    public async Task AYearlySubscription_FiresOnce()
    {
        Charge("Example Cloud", 120m, "2025-03-10", "2026-03-10");
        await EvaluateOn("2026-03-11");

        Charge("Example Cloud", 144m, "2027-03-10");
        AssertFired(await EvaluateOn("2027-03-11"), "Example Cloud", 120m, 144m);

        for (var month = new DateTime(2027, 4, 1); month < new DateTime(2028, 3, 1); month = month.AddMonths(1))
            Assert.Null((await EvaluateOn(month)).TriggeredAt);
    }

    [Fact]
    public async Task ASubscriptionInAnotherCurrency_ComparesTheAmountsItIsChargedIn()
    {
        // The strict exchange mocks fail the evaluation if a rate is asked for.
        Charge("Streambox", 10m, _usd, "2026-07-15", "2026-08-15", "2026-09-15", "2026-10-15");
        await EvaluateOn("2026-10-16");
        Charge("Streambox", 10m, _usd, "2026-11-15", "2026-12-15");
        Assert.False((await EvaluateOn("2026-12-16")).IsTriggered);

        Charge("Streambox", 12m, _usd, "2027-01-15", "2027-02-15");
        AssertFired(await EvaluateOn("2027-02-16"), "Streambox", 10m, 12m);
    }

    // ---- nothing old ----

    [Fact]
    public async Task ANewAlert_DoesNotFireForAnOldPriceChange()
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15", "2026-08-15", "2026-09-15");
        Charge("Example Cloud", 120m, "2025-01-10", "2026-01-10");
        Charge("Example Backup", 120m, "2024-12-05", "2025-12-05");
        Charge("Example Backup", 144m, "2026-12-05");
        Charge("Streambox", 46m, "2026-10-15", "2026-11-15", "2026-12-15");

        // Two months after the last yearly payment, which was the first one at its new price.
        Charge("Streambox", 46m, "2027-01-15");
        for (var month = 2; month <= 6; month++)
        {
            Charge("Streambox", 46m, $"2027-{month:00}-15");
            Assert.False((await EvaluateOn($"2027-{month:00}-16")).IsTriggered);
        }
    }

    [Fact]
    public async Task ANewAlert_StillFiresForAChangeInTheLatestPayment()
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15");

        AssertFired(await EvaluateOn("2026-07-29"), "Streambox", 40m, 46m);
        AssertAlreadyReported(await EvaluateOn("2026-08-20"), 6m);
    }

    [Fact]
    public async Task ASubscriptionFoundLater_DoesNotFireForItsOldPriceChange()
    {
        await CheckedAt40();

        Charge("Example Gym", 100m, "2026-02-20", "2026-03-20", "2026-04-20", "2026-05-20");
        Charge("Example Gym", 120m, "2026-06-20", "2026-07-20", "2026-08-20", "2026-09-20", "2026-10-20");

        Assert.False((await EvaluateOn("2026-11-01")).IsTriggered);
    }

    [Fact]
    public async Task HistoryImportedLater_DoesNotFire()
    {
        await CheckedAt40();

        Charge("Streambox", 34m, "2026-03-15", "2026-04-15", "2026-05-15", "2026-06-15");

        Assert.False((await EvaluateOn("2026-10-17")).IsTriggered);
    }

    [Fact]
    public async Task AnUpdate_DoesNotFireForAChangeFromBeforeIt()
    {
        // Healthy, and without a memory: how an alert was stored after its last reported change had ended.
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        Charge("Streambox", 46m, "2026-07-15", "2026-08-15", "2026-09-15");

        Assert.False((await EvaluateOn("2026-09-16")).IsTriggered);
        Charge("Streambox", 46m, "2026-10-15");
        Assert.False((await EvaluateOn("2026-10-16")).IsTriggered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AChangeReportedBeforeTheUpdate_DoesNotFireAgain(bool nextPaymentArrivesWithTheUpdate)
    {
        Charge("Streambox", 40m, "2026-04-15", "2026-05-15", "2026-06-15");
        var id = await PatternIdOn("2026-06-16");
        Charge("Streambox", 46m, "2026-07-15");
        _alert.RecordTrigger(6m, $"SubscriptionPriceChange:Subs={id}:40.00->46.00:20260715", Date("2026-07-16"));

        if (!nextPaymentArrivesWithTheUpdate) AssertAlreadyReported(await EvaluateOn("2026-07-29"), 6m);

        for (var month = 8; month <= 12; month++)
        {
            Charge("Streambox", 46m, $"2026-{month:00}-15");
            Assert.False((await EvaluateOn($"2026-{month:00}-16")).IsTriggered);
        }

        Charge("Streambox", 52m, "2027-01-15", "2027-02-15");
        AssertFired(await EvaluateOn("2027-02-16"), "Streambox", 46m, 52m);
    }

    // ---- small changes ----

    [Fact]
    public async Task ASmallChange_IsReportedFromTheLastTwoPaymentsOnly()
    {
        await CheckedAt40();
        Charge("Streambox", 41m, "2026-11-15");
        AssertFired(await EvaluateOn("2026-11-16"), "Streambox", 40m, 41m);
        AssertAlreadyReported(await EvaluateOn("2026-11-17"), 1m);

        Charge("Streambox", 41.5m, "2026-12-15", "2027-01-15");
        Assert.False((await EvaluateOn("2027-01-16")).IsTriggered);
    }

    [Fact]
    public async Task AnAmountThatVariesEveryTime_FiresAsOftenAsTheLastTwoPaymentsDiffer()
    {
        decimal[] amounts = [100, 102, 99, 101, 103, 100, 98, 101, 104, 104, 100, 99, 102, 102, 101, 103, 98, 100];
        var fired = 0;
        for (var i = 0; i < amounts.Length; i++)
        {
            Charge("Example Power", amounts[i], Date("2026-01-10").AddMonths(i));
            // Two payments at a time, as an import every other month brings them.
            if (i < 7 || i % 2 == 0) continue;

            var outcome = await EvaluateOn(Date("2026-01-11").AddMonths(i));
            var change = amounts[i] - amounts[i - 1];
            Assert.Equal((change != 0, change), (outcome.TriggeredAt is not null, outcome.CurrentValue));
            Assert.Null((await EvaluateOn(Date("2026-01-12").AddMonths(i))).TriggeredAt);
            if (outcome.TriggeredAt is not null) fired++;
        }

        Assert.Equal(4, fired);
    }

    // ---- corrections and the settings of the alert ----

    [Fact]
    public async Task ALastPaymentThatIsDeletedAndAddedAgain_DoesNotFireAgain()
    {
        await CheckedAt40();
        Charge("Streambox", 46m, "2026-11-15");
        await EvaluateOn("2026-11-16");
        Charge("Streambox", 46m, "2026-12-15");
        await EvaluateOn("2026-12-16");

        _ledger.RemoveLast();
        Assert.Null((await EvaluateOn("2026-12-17")).TriggeredAt);
        Assert.Null((await EvaluateOn("2026-12-18")).TriggeredAt);
        Charge("Streambox", 46m, "2026-12-15");
        Assert.Null((await EvaluateOn("2026-12-19")).TriggeredAt);
    }

    [Fact]
    public async Task AChangeBelowTheThreshold_FiresOnceTheThresholdIsLowered()
    {
        _alert = NewAlert(AlertComparisonOperator.GreaterThan, 10m);
        await CheckedAt40();
        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        Assert.False((await EvaluateOn("2026-12-16")).IsTriggered);

        _alert.Threshold = 5m;

        AssertFired(await EvaluateOn("2026-12-17"), "Streambox", 40m, 46m);
        AssertAlreadyReported(await EvaluateOn("2026-12-18"), 6m);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AChangeWhileTheAlertWasOff_DoesNotFireWhenItIsTurnedOn(bool evaluatedWhileOff, bool throughTheForm)
    {
        await CheckedAt40();
        await SetEnabled(false);
        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        if (evaluatedWhileOff) Assert.Equal(AlertTriggerStatus.Disabled, (await EvaluateOn("2026-12-16")).Status);

        await SetEnabled(true);

        Assert.False((await EvaluateOn("2026-12-17")).IsTriggered);

        async Task SetEnabled(bool isEnabled)
        {
            if (throughTheForm) Edit(isEnabled: isEnabled);
            else await CreateService(Date("2026-12-16")).SetEnabledAsync(_userId, _alert.Id, isEnabled, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AnotherThresholdOrOperator_DoesNotRepeatAReportedChange_AndSeesOneThatDidNotMatch()
    {
        _alert = NewAlert(AlertComparisonOperator.GreaterThan, 5m);
        await CheckedAt40();
        Charge("Example Gym", 100m, "2026-08-10", "2026-09-10", "2026-10-10");
        await EvaluateOn("2026-10-17");
        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        Charge("Example Gym", 80m, "2026-11-10", "2026-12-10");
        AssertFired(await EvaluateOn("2026-12-16"), "Streambox", 40m, 46m);

        Edit(threshold: 20m);
        Assert.False((await EvaluateOn("2026-12-17")).IsTriggered);
        Edit(threshold: 3m);
        AssertAlreadyReported(await EvaluateOn("2026-12-18"), 6m);
        Assert.Equal((AlertTriggerStatus.Triggered, Date("2026-12-16")), (_alert.LastStatus, _alert.LastTriggeredAt));
        Edit(comparison: AlertComparisonOperator.NotEqual);
        AssertFired(await EvaluateOn("2026-12-19"), "Example Gym", 100m, 80m);
    }

    [Fact]
    public async Task AnotherSubscription_StartsLikeANewAlert()
    {
        Charge("Example Gym", 100m, "2026-07-20", "2026-08-20", "2026-09-20", "2026-10-20");
        var gym = await PatternIdOn("2026-10-21");
        await CheckedAt40();
        await EvaluateOn("2026-10-21");
        Charge("Example Gym", 120m, "2026-11-20", "2026-12-20");

        // Not evaluated in between, so the change would still be new to the old memory.
        Edit(subscriptionId: gym);
        Assert.False((await EvaluateOn("2026-12-21")).IsTriggered);

        Charge("Example Gym", 130m, "2027-01-20", "2027-02-20");
        AssertFired(await EvaluateOn("2027-02-21"), "Example Gym", 120m, 130m);
    }

    [Theory]
    [InlineData(41)]
    [InlineData(46)]
    public async Task AMissingEarlierPaymentAddedLater_DoesNotFire(decimal amount)
    {
        Charge("Streambox", 40m, "2026-05-15", "2026-06-15", "2026-07-15", "2026-08-15", "2026-10-15");
        Assert.False((await EvaluateOn("2026-10-16")).IsTriggered);

        Charge("Streambox", amount, "2026-09-15");

        Assert.False((await EvaluateOn("2026-10-17")).IsTriggered);
        Assert.False((await EvaluateOn("2026-10-18")).IsTriggered);
    }

    [Fact]
    public async Task AnAlertForOneSubscription_IgnoresTheOthers()
    {
        Charge("Example Gym", 100m, "2026-07-20", "2026-08-20", "2026-09-20", "2026-10-20");
        _alert = NewAlert(subscriptionId: await PatternIdOn("2026-10-21"));
        await CheckedAt40();
        await EvaluateOn("2026-10-21");
        Charge("Streambox", 46m, "2026-11-15", "2026-12-15");
        Assert.False((await EvaluateOn("2026-12-16")).IsTriggered);

        Charge("Example Gym", 120m, "2026-11-20", "2026-12-20");
        AssertFired(await EvaluateOn("2026-12-21"), "Example Gym", 100m, 120m);
    }

    // ---- what is stored ----

    [Fact]
    public async Task TheAlertIsSaved_OnlyWhenAPaymentIsNew()
    {
        await CheckedAt40();
        await EvaluateOn("2026-10-17");
        await EvaluateOn("2026-10-18");
        _alerts.Verify(x => x.TrySaveTriggerState(_alert, It.IsAny<AlertTriggerState>(), It.IsAny<CancellationToken>()), Times.Once);

        Charge("Streambox", 40m, "2026-11-15");
        await EvaluateOn("2026-11-16");
        await EvaluateOn("2026-11-17");
        _alerts.Verify(x => x.TrySaveTriggerState(_alert, It.IsAny<AlertTriggerState>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        Assert.Null(_alert.UpdatedAt);
    }

    // Prices up to 466.55 take three characters, and the ids and dates are always equally long.
    [Theory]
    [InlineData(36, 35)]
    [InlineData(70, 28)]
    public void ReportedChanges_StayStored_WhenNewerOnesDoNotMatch(int subscriptions, int notMatching)
    {
        _alert = NewAlert(AlertComparisonOperator.GreaterThan, 5m);
        var reported = Subscriptions(subscriptions, 40m, 46m, new DateTime(2026, 7, 1));
        Assert.True(EvaluateAndStore(reported).IsNew);

        List<RecurringTransactionResult> all = [.. reported, .. Subscriptions(notMatching, 40m, 41m, new DateTime(2026, 7, 20))];

        for (var i = 0; i < 3; i++)
        {
            var result = EvaluateAndStore(all);
            Assert.Equal((true, false, subscriptions), (result.ConditionMet, result.IsNew, result.OccurrenceCount));
        }
    }

    [Theory]
    [InlineData(35, 35)]
    [InlineData(70, 70)]
    [InlineData(71, 70)]
    [InlineData(300, 70)]
    public void ManyMatchingChangesAtOnce_FireOnce_AndTheOnesThatFitStayVisible(int subscriptions, int visible)
    {
        var changes = Subscriptions(subscriptions, 40m, 46m, new DateTime(2026, 7, 1));

        var first = EvaluateAndStore(changes);
        Assert.Equal((true, subscriptions), (first.IsNew, first.OccurrenceCount));

        for (var i = 0; i < 3; i++)
        {
            var result = EvaluateAndStore(changes);
            Assert.Equal((true, false, visible), (result.ConditionMet, result.IsNew, result.OccurrenceCount));
        }
    }

    [Theory]
    [InlineData(98, 98)]
    [InlineData(99, 98)]
    [InlineData(300, 98)]
    public void AsManySubscriptionsAsFit_AreRemembered(int subscriptions, int remembered)
    {
        EvaluateAndStore(Subscriptions(subscriptions, 40m, 40m, new DateTime(2026, 7, 1)));

        var memory = CheckedSubscriptions.Read(_alert.LastTriggeredConditionFingerprint);

        Assert.Equal((remembered, subscriptions > remembered), (memory.ById.Count, memory.IsIncomplete));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(46_655, true)]
    [InlineData(1_234_567_890, true)]
    public void ACheckedSubscription_IsReadAsItWasWritten(int cents, bool isReported)
    {
        var entry = new CheckedSubscription(CheckedSubscription.IdOf(Guid.NewGuid()), new DateTime(2026, 7, 15), new(cents / 100m, isReported));

        Assert.Equal(entry, CheckedSubscription.Parse(entry.ToString()));
        Assert.Equal(entry with { Comparison = null }, CheckedSubscription.Parse(entry.ToShortString()));
    }

    [Fact]
    public void AFingerprintThatCannotBeRead_IsTreatedAsNothingChecked()
    {
        _alert.LastTriggeredConditionFingerprint = "PriceChecks=,broken,ABCDEF7a!,ABCDEF7MM!!x,ABCDEF7MMZZZZZZZZZZZZZZZ";

        var result = new SubscriptionPriceChangeConditionEvaluator().Evaluate(_alert, new AlertEvaluationSnapshot());

        Assert.False(result.ConditionMet);
        Assert.Equal("PriceChecks=", result.Fingerprint);
    }

    private static List<RecurringTransactionResult> Subscriptions(int count, decimal previous, decimal last, DateTime charged) =>
        Enumerable.Range(0, count)
            .Select(i => new RecurringTransactionResult($"Subscription {i}", last)
            {
                PatternId = Guid.NewGuid(),
                PreviousAmount = previous,
                LastAmount = last,
                LastChargeDate = charged.AddDays(i % 5)
            })
            .ToList();

    private AlertConditionResult EvaluateAndStore(IReadOnlyList<RecurringTransactionResult> subscriptions)
    {
        var today = new DateTime(2026, 7, 25);
        var result = new SubscriptionPriceChangeConditionEvaluator().Evaluate(
            _alert, new AlertEvaluationSnapshot { Subscriptions = subscriptions, EvaluationDate = today });
        Assert.InRange(result.Fingerprint.Length, 0, FinancialAlert.FingerprintMaxLength);
        _alert.LastTriggeredConditionFingerprint = result.Fingerprint;
        return result;
    }

    private static void AssertFired(AlertEvaluationOutcome outcome, string subscription, decimal from, decimal to)
    {
        Assert.NotNull(outcome.TriggeredAt);
        Assert.Equal(to - from, outcome.CurrentValue);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"Subscription '{subscription}' price changed from {from:N2} to {to:N2}"),
            outcome.Message);
    }

    private static void AssertAlreadyReported(AlertEvaluationOutcome outcome, decimal change)
    {
        Assert.True(outcome.IsTriggered);
        Assert.Null(outcome.TriggeredAt);
        Assert.Equal((DeDuplicationReason.UnchangedCondition, change), (outcome.DeDuplicationReason, outcome.CurrentValue));
    }

    private static FinancialAlert NewAlert(
        AlertComparisonOperator comparison = AlertComparisonOperator.NotEqual, decimal threshold = 0m, Guid? subscriptionId = null) =>
        new(_userId, "Price", AlertType.SubscriptionPriceChange, comparison, threshold, subscriptionId: subscriptionId);

    private async Task CheckedAt40()
    {
        Charge("Streambox", 40m, "2026-07-15", "2026-08-15", "2026-09-15", "2026-10-15");
        Assert.False((await EvaluateOn("2026-10-16")).IsTriggered);
    }

    private Task<AlertEvaluationOutcome> EvaluateOn(string today) => EvaluateOn(Date(today));

    private async Task<AlertEvaluationOutcome> EvaluateOn(DateTime today) =>
        Assert.Single(await CreateService(today).EvaluateAlertsAsync(_userId, TestContext.Current.CancellationToken));

    private FinancialAlertService CreateService(DateTime today) => new(
        _alerts.Object, _ledger, Mock.Of<ICurrencyRepository>(), CreateDetector(today),
        new FinancialAlertEvaluator([new SubscriptionPriceChangeConditionEvaluator()]),
        new FakeDateTimeProvider(today), NullLogger<FinancialAlertService>.Instance);

    private void Edit(bool? isEnabled = null, decimal? threshold = null, AlertComparisonOperator? comparison = null, Guid? subscriptionId = null) =>
        _alert.UpdateFrom(new UpdateFinancialAlert(
            _alert.Title, _alert.AlertType, isEnabled ?? _alert.IsEnabled, comparison ?? _alert.ComparisonOperator,
            threshold ?? _alert.Threshold, SubscriptionId: subscriptionId ?? _alert.SubscriptionId));

    private async Task<Guid> PatternIdOn(string today) =>
        Assert.Single(await CreateDetector(Date(today)).GetRecurringTransactions(_userId, TestContext.Current.CancellationToken)).PatternId;

    private RecurringTransactionDetectorService CreateDetector(DateTime today) =>
        new(_ledger, _subscriptions.Object, Mock.Of<ICurrencyExchangeService>(MockBehavior.Strict),
            Mock.Of<IExchangeRateRepository>(MockBehavior.Strict), new FakeDateTimeProvider(today));

    private void Charge(string merchant, decimal amount, params string[] dates) => Charge(merchant, amount, 0, dates);

    private void Charge(string merchant, decimal amount, int currencyId, params string[] dates)
    {
        foreach (var date in dates)
            _ledger.Add(currencyId, Date(date), -amount, [], merchant, merchant);
    }

    private void Charge(string merchant, decimal amount, DateTime date) => _ledger.Add(0, date, -amount, [], merchant, merchant);

    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}