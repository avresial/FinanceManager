using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Labels.Entities;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Application.Labels.RecurringTransactions;

/// <summary>Which charges count as a new price of a running subscription and which stay apart.</summary>
[Trait("Category", "Unit")]
public class RecurringPriceChangesTests
{
    private const string _merchant = "Example Store";

    [Theory]
    [InlineData(RecurringCadence.Weekly, "2026-07-01,2026-07-08,2026-07-15,2026-07-22", "2026-07-29", 199.33)]
    [InlineData(RecurringCadence.Weekly, "2026-07-04,2026-07-11,2026-07-18,2026-07-25", "2026-08-03", 199.33)] // Saturday charge moved to Monday.
    [InlineData(RecurringCadence.Monthly, "2026-04-15,2026-05-15,2026-06-15", "2026-07-15", 46)]
    [InlineData(RecurringCadence.Monthly, "2026-03-15,2026-04-15,2026-05-15", "2026-06-17", 46)] // Moved over a weekend.
    [InlineData(RecurringCadence.Monthly, "2026-01-31,2026-02-28,2026-03-31", "2026-04-30", 46)]
    [InlineData(RecurringCadence.Quarterly, "2026-01-10,2026-04-10", "2026-07-10", 15.33)]
    [InlineData(RecurringCadence.Annual, "2024-06-01,2025-06-02", "2026-06-01", 3.83)]
    public void ANewPrice_WhereTheNextChargeIsExpected_ContinuesTheSeries(RecurringCadence cadence, string dates, string changed, double monthlyCost)
    {
        // Ten times the amounts for the yearly case, whose monthly cost would otherwise be too small to be reported.
        var scale = cadence is RecurringCadence.Annual ? 10m : 1m;
        (string, decimal)[] old = [.. dates.Split(',').Select(x => (x, 40m * scale))];

        var result = Assert.Single(Detect(Date(changed).AddDays(1), [.. old, (changed, 46m * scale)])).Result;

        Assert.Equal((cadence, 40m * scale, 46m * scale, Date(changed)), (result.Cadence, result.PreviousAmount, result.LastAmount, result.LastChargeDate));
        Assert.InRange(result.MonthlyCost, (decimal)monthlyCost * scale - 0.05m, (decimal)monthlyCost * scale + 0.05m);
        Assert.Equal(old.Length + 1, result.Entries.Count);
    }

    [Theory]
    [InlineData(19.99)]
    [InlineData(80.01)]
    public void AnAmountBelowHalfOrAboveDouble_IsNotANewPrice(double amount) =>
        AssertStaysAt40([("2026-07-15", (decimal)amount)]);

    [Fact]
    public void AnUnexpectedDate_IsNotANewPrice() => AssertStaysAt40([("2026-07-21", 46m)]);

    [Fact]
    public void TwoChargesNearTheExpectedDate_AreAmbiguous() =>
        AssertStaysAt40([("2026-07-14", 46m), ("2026-07-17", 55m)]);

    [Fact]
    public void TheSameNewAmountTwiceNearTheExpectedDate_IsAmbiguous() =>
        AssertStaysAt40([("2026-07-14", 46m), ("2026-07-17", 46m)]);

    [Fact]
    public void AOneOffNearTheExpectedDate_WhileTheOldPriceIsCharged_IsNotANewPrice()
    {
        AssertStaysAt40([("2026-07-15", 40m), ("2026-07-16", 46m)]);
        // The regular charge arrives after the one-off, even outside the usual window.
        AssertStaysAt40([("2026-07-14", 46m), ("2026-07-22", 40m)]);
    }

    [Fact]
    public void AnAmountAlreadyChargedAlongsideTheOldPrice_IsNotANewPrice() =>
        // A second plan that started a month earlier and is still too short to be reported.
        AssertStaysAt40([("2026-06-15", 46m), ("2026-07-15", 46m)]);

    [Fact]
    public void AChargeAnotherSubscriptionWaitsFor_IsAmbiguous()
    {
        // Both plans are due around 15 July and only one charge came.
        var patterns = Detect(Date("2026-07-16"),
            ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m),
            ("2026-04-17", 60m), ("2026-05-17", 60m), ("2026-06-17", 60m),
            ("2026-07-15", 50m));

        Assert.Equal([40m, 60m], patterns.Select(x => x.Result.LastAmount).Order());
    }

    [Theory]
    [InlineData("2026-02-03,2026-03-03,2026-04-03,2026-05-03")] // Looked at after the plan that changed its price.
    [InlineData("2025-11-03,2025-12-03,2026-01-03,2026-02-03,2026-03-03,2026-04-03,2026-05-03")] // Looked at before it.
    public void AChargeThatAPlanWithAnEarlierPriceChangeWaitsFor_IsAmbiguous(string dates)
    {
        // Both plans are due around 1 June and only one charge came.
        (string, decimal)[] other = [.. dates.Split(',').Select(x => (x, 40m))];
        var patterns = Detect(Date("2026-06-04"),
            [("2026-01-01", 10m), ("2026-02-01", 10m), ("2026-03-01", 10m), ("2026-04-01", 12m), ("2026-05-01", 12m), .. other, ("2026-06-03", 20m)]);

        Assert.Equal([12m, 40m], patterns.Select(x => x.Result.LastAmount).Order());
    }

    [Fact]
    public void AChargeOfAJoinedSubscription_IsNotUsedTwice()
    {
        // The first plan goes from 40 to 46. The second one ends in May, and the first one's June charge is near its date.
        var patterns = Detect(Date("2026-06-10"),
            ("2026-01-01", 40m), ("2026-02-01", 40m), ("2026-03-01", 40m), ("2026-04-01", 46m), ("2026-05-01", 46m), ("2026-06-01", 46m),
            ("2026-02-03", 60m), ("2026-03-03", 60m), ("2026-04-03", 60m), ("2026-05-03", 60m));

        Assert.Equal([(46m, 6), (60m, 4)], patterns.Select(x => (x.Result.LastAmount, x.Result.Entries.Count)).Order());
    }

    [Fact]
    public void AnEndedPlan_IsNotContinuedByAnotherRunningOne()
    {
        var patterns = Detect(Date("2026-07-20"),
            ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m),
            ("2026-04-16", 60m), ("2026-05-16", 60m), ("2026-06-16", 60m), ("2026-07-16", 60m));

        Assert.Equal([(40m, 0m), (60m, 0m)], patterns.Select(x => (x.Result.LastAmount, x.Result.PriceDelta)).Order());
    }

    [Fact]
    public void AMonthlyPlanReplacedByAWeeklyOne_IsNotAPriceChange()
    {
        var patterns = Detect(Date("2026-08-06"),
            ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m),
            ("2026-07-15", 25m), ("2026-07-22", 25m), ("2026-07-29", 25m), ("2026-08-05", 25m));

        Assert.Equal([RecurringCadence.Weekly, RecurringCadence.Monthly], patterns.Select(x => x.Result.Cadence).Order());
    }

    [Fact]
    public void ANewPriceSplitOverOneDay_IsOneChargeWithItsTotal()
    {
        var result = Assert.Single(Detect(Date("2026-07-20"),
            ("2026-04-15", 20m), ("2026-04-15", 20m), ("2026-05-15", 20m), ("2026-05-15", 20m), ("2026-06-15", 20m), ("2026-06-15", 20m),
            ("2026-07-15", 23m), ("2026-07-15", 23m))).Result;

        Assert.Equal((40m, 46m, 46m, 8), (result.PreviousAmount, result.LastAmount, result.MonthlyCost, result.Entries.Count));
    }

    [Fact]
    public void JoiningSplitCharges_PreservesDateAndWithinDayEntryOrder()
    {
        var oldPrice = new RecurringCluster([
            new(_merchant, Date("2026-06-15").AddHours(17), 21m, 4),
            new(_merchant, Date("2026-04-15"), 19m, 1),
            new(_merchant, Date("2026-06-15").AddHours(8), 19m, 5),
            new(_merchant, Date("2026-05-15"), 21m, 2),
            new(_merchant, Date("2026-05-15"), 19m, 3),
            new(_merchant, Date("2026-04-15"), 21m, 6)
        ]);
        var newPrice = new RecurringCluster([
            new(_merchant, Date("2026-07-15"), 24m, 7),
            new(_merchant, Date("2026-07-15"), 22m, 8)
        ]);

        var joined = Assert.Single(RecurringPriceChanges.Join(
            [oldPrice, newPrice], new SimilarMerchants([_merchant]), _ => true, CancellationToken.None));

        Assert.Equal(RecurringCadence.Monthly, joined.Cadence);
        Assert.Equal([40m, 40m, 40m, 46m], joined.Occurrences.Select(charge => charge.Amount));
        Assert.Equal([1L, 6L, 2L, 3L, 4L, 5L, 7L, 8L], joined.Entries.Select(entry => entry.EntryId));
        Assert.Equal([7L, 8L], joined.CurrentPriceEntries.Select(entry => entry.EntryId));
        Assert.Equal([20m], joined.PreviousReferenceAmounts);
    }

    [Fact]
    public void Join_ObservesCancellationWithTheSuppliedToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cluster = new RecurringCluster([new(_merchant, Date("2026-04-15"), 40m, 1)]);

        var exception = Assert.Throws<OperationCanceledException>(() => RecurringPriceChanges.Join(
            [cluster], new SimilarMerchants([_merchant]), _ => true, cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public void FewOneOffPurchasesAtTheMerchant_DoNotHideThePriceChange() =>
        Assert.Equal(6m, Assert.Single(Detect(Date("2026-07-20"),
            ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m), ("2026-07-15", 46m),
            ("2026-05-02", 9m), ("2026-05-28", 129m), ("2026-06-26", 61m))).Result.PriceDelta);

    [Fact]
    public void ManyIrregularPurchasesInThePriceRange_MakeTheNextOneAmbiguous() =>
        Assert.Equal(40m, Assert.Single(Detect(Date("2026-07-20"),
            ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m), ("2026-07-15", 46m),
            ("2026-05-02", 33m), ("2026-05-28", 72m), ("2026-06-26", 61m))).Result.LastAmount);

    [Fact]
    public void AnUnprovenSeries_IsNotContinued() =>
        Assert.Empty(Detect(Date("2026-07-20"), ("2026-05-15", 40m), ("2026-06-15", 40m), ("2026-07-15", 46m)));

    [Fact]
    public void APriceThatChangesEveryMonth_IsNotFollowed() =>
        Assert.True(Assert.Single(Detect(Date("2026-08-20"),
            ("2026-03-15", 40m), ("2026-04-15", 40m), ("2026-05-15", 40m),
            ("2026-06-15", 46m), ("2026-07-15", 53m), ("2026-08-15", 61m))).Result.LastAmount < 61m);

    private static void AssertStaysAt40((string, decimal)[] later)
    {
        var result = Assert.Single(Detect(Date("2026-07-25"), [("2026-03-15", 40m), ("2026-04-15", 40m), ("2026-05-15", 40m), ("2026-06-15", 40m), .. later])).Result;

        Assert.Equal((40m, 0m, 40m), (result.LastAmount, result.PriceDelta, result.MonthlyCost));
    }

    private static List<RecurringPattern> Detect(DateTime asOf, params (string Date, decimal Amount)[] charges) =>
        RecurringPatternDetector.Detect(
            charges.Select((x, index) => new RecurringEntry(_merchant, Date(x.Date), x.Amount, index + 1)), asOf, isIncome: false);

    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}