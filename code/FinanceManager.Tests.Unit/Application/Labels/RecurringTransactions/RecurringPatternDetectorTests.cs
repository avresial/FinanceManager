using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Labels.Entities;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Application.Labels.RecurringTransactions;

[Trait("Category", "Unit")]
public class RecurringPatternDetectorTests
{
    private const string _shop = "Corner Pharmacy";
    private static readonly DateTime _asOf = new(2026, 7, 29);

    [Fact]
    public void IrregularSimilarPurchases_WithoutOtherPurchases_AreNotReported() =>
        // Gaps of 22 and 44 days.
        Assert.Empty(Detect(Purchases(_shop, ("2026-05-10", 50m), ("2026-06-01", 51.20m), ("2026-07-15", 49.40m))));

    [Fact]
    public void IrregularSimilarPurchases_AmongOtherPurchases_AreNotReported_EvenWhenTheirDatesLineUp() =>
        Assert.Empty(Detect(Purchases(_shop,
            ("2026-05-10", 50m), ("2026-06-11", 51.20m), ("2026-07-09", 49.40m),
            ("2026-05-19", 12.30m), ("2026-06-02", 87.15m), ("2026-06-27", 23.80m))));

    [Fact]
    public void IrregularPurchases_WithTwoSimilarAmountGroups_ProduceNoPatterns() =>
        Assert.Empty(Detect(Purchases(_shop,
            ("2026-04-18", 31.10m), ("2026-05-24", 30.20m), ("2026-06-15", 31.75m), ("2026-07-27", 30.90m),
            ("2026-05-03", 74.50m), ("2026-05-26", 76.10m), ("2026-07-08", 73.90m),
            ("2026-04-29", 12.40m), ("2026-06-20", 140m), ("2026-07-11", 18.25m))));

    [Fact]
    public void SamePriceBoughtOffSchedule_AmongOtherPurchases_IsNotReported() =>
        Assert.Empty(Detect(Purchases(_shop,
            ("2026-05-10", 24.99m), ("2026-06-01", 24.99m), ("2026-07-15", 24.99m),
            ("2026-05-19", 12.30m), ("2026-06-27", 87.15m))));

    [Fact]
    public void TwoDifferentAmountsAQuarterApart_AreNotReported() =>
        Assert.Empty(Detect(Purchases(_shop, ("2026-04-10", 90m), ("2026-07-10", 92m))));

    [Theory]
    [InlineData(RecurringCadence.Weekly, "2026-07-01,2026-07-08,2026-07-16,2026-07-22")]
    [InlineData(RecurringCadence.Weekly, "2026-07-04,2026-07-11,2026-07-20,2026-07-25")] // Saturday charge moved to Monday.
    [InlineData(RecurringCadence.Monthly, "2026-05-15,2026-06-15,2026-07-15")]
    [InlineData(RecurringCadence.Monthly, "2026-05-02,2026-06-02,2026-07-06")] // Moved over a long weekend.
    [InlineData(RecurringCadence.Monthly, "2026-01-31,2026-02-28,2026-03-31")]
    [InlineData(RecurringCadence.Monthly, "2027-01-29,2027-02-26,2027-03-31")] // Last working day.
    [InlineData(RecurringCadence.Quarterly, "2026-04-04,2026-07-06")]
    [InlineData(RecurringCadence.Annual, "2025-06-01,2026-06-03")]
    public void FixedPriceSubscription_WithMinimumOccurrences_IsReported_DespiteOtherPurchases(
        RecurringCadence cadence,
        string dates)
    {
        var charges = dates.Split(',').Select(date => (Date: date, Amount: 120m)).ToArray();
        var last = Date(charges[^1].Date);
        var oneOffs = Enumerable.Range(1, 5)
            .Select(i => (last.AddDays(-i * i * 3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 10m * i * i + 3m))
            .ToArray();

        var pattern = Assert.Single(RecurringPatternDetector.Detect(
            Purchases("Example Store", [.. charges, .. oneOffs]), last.AddDays(5), isIncome: false));

        Assert.Equal(cadence, pattern.Result.Cadence);
        Assert.Equal(120m, pattern.Result.LastAmount);
    }

    [Fact]
    public void PriceChangeWithinTolerance_KeepsSubscription_DespiteOtherPurchases()
    {
        var pattern = Assert.Single(Detect(Purchases("Example Store",
            ("2026-05-15", 40m), ("2026-06-15", 40m), ("2026-07-15", 41.50m),
            ("2026-05-22", 7m), ("2026-06-03", 96m), ("2026-07-02", 15m))));

        Assert.Equal(1.50m, pattern.Result.PriceDelta);
    }

    [Fact]
    public void SeveralSubscriptionsAtOneMerchant_StaySeparate_DespiteOneOffPurchases()
    {
        var patterns = Detect(Purchases("Example App Store",
            ("2026-05-04", 19.99m), ("2026-06-04", 19.99m), ("2026-07-04", 19.99m),
            ("2026-05-17", 49.99m), ("2026-06-17", 49.99m), ("2026-07-17", 49.99m),
            ("2026-05-09", 4.99m), ("2026-05-28", 129m), ("2026-06-21", 8.49m), ("2026-07-11", 74.90m)));

        Assert.Equal([19.99m, 49.99m], patterns.Select(x => x.Result.MonthlyCost).Order());
        Assert.All(patterns, x => Assert.Equal(3, x.Result.Entries.Count));
    }

    [Fact]
    public void VaryingAmountsOnSchedule_AmongOtherPurchases_NeedTwiceTheOccurrences()
    {
        // A foreign-currency subscription: the converted amount differs every month.
        (string, decimal)[] charges =
        [
            ("2026-02-12", 40.10m), ("2026-03-12", 40.45m), ("2026-04-12", 39.80m),
            ("2026-05-12", 40.30m), ("2026-06-12", 39.95m), ("2026-07-12", 40.60m)
        ];
        (string, decimal)[] oneOffs = [("2026-04-20", 9m), ("2026-05-25", 130m), ("2026-06-03", 17m), ("2026-07-01", 71m)];

        Assert.Single(Detect(Purchases("Example App Store", [.. charges, .. oneOffs])));
        Assert.Empty(Detect(Purchases("Example App Store", [.. charges[1..], .. oneOffs])));
    }

    [Fact]
    public void BillWithSlightlyVaryingAmounts_IsReported() =>
        Assert.Single(Detect(Purchases("Example Energy",
            ("2026-04-08", 101.20m), ("2026-05-11", 99.75m), ("2026-06-09", 103.10m), ("2026-07-07", 100.40m))));

    [Fact]
    public void MonthlyBill_IsReported_WhenEarlierAmountsDifferedWidely() =>
        Assert.Single(Detect(Purchases("Example Energy",
            ("2025-12-10", 240m), ("2026-01-10", 290m), ("2026-02-10", 260m), ("2026-03-10", 190m), ("2026-04-10", 150m),
            ("2026-05-11", 101m), ("2026-06-10", 99m), ("2026-07-10", 102m))));

    [Fact]
    public void SeveralVaryingBillsAtOneMerchant_StaySeparate() =>
        Assert.Equal(2, Detect(Purchases("Example Insurance",
            ("2025-03-01", 610m), ("2026-03-01", 625m),
            ("2025-06-10", 257m), ("2026-06-10", 262m))).Count);

    [Fact]
    public void Salary_WithMovingPaydayAndVaryingAmounts_IsReported() =>
        Assert.Single(Detect(Purchases("Example Employer",
            ("2026-03-27", 5_010m), ("2026-04-30", 4_960m), ("2026-05-29", 5_075m), ("2026-06-26", 5_000m)), isIncome: true));

    [Theory]
    [InlineData(5_000, 5_000, 5_000)]
    [InlineData(5_000, 5_010, 5_020)]
    public void Salary_WithEarlyDecemberPayday_IsReported(int november, int december, int january) =>
        Assert.Single(RecurringPatternDetector.Detect(
            Purchases("Example Employer", ("2025-11-28", november), ("2025-12-22", december), ("2026-01-30", january)),
            new DateTime(2026, 2, 5),
            isIncome: true));

    [Fact]
    public void QuarterlyCharge_SplitIntoTwoEntriesPerDay_IsReported() =>
        Assert.Single(Detect(Purchases("Example Insurance",
            ("2026-04-10", 49m), ("2026-04-10", 51m), ("2026-07-10", 49m), ("2026-07-10", 51m))));

    [Fact]
    public void Subscription_IsReported_AfterItsBillingDayChanged() =>
        Assert.Single(Detect(Purchases("Example Streaming",
            ("2026-02-05", 30m), ("2026-03-05", 30m), ("2026-04-05", 30m), ("2026-05-05", 30m),
            ("2026-06-18", 30m), ("2026-07-18", 30m))));

    [Fact]
    public void MerchantSimilarToTwoOthers_JoinsTheOneChargedFirst()
    {
        // The middle name is similar to both others, which are not similar to each other.
        const string first = "abcdefgh", middle = "abcdefxy", last = "abcdzwxy";
        Assert.False(MerchantSimilarity.IsSameMerchant(first, last));
        RecurringEntry[] entries =
        [
            new(middle, Date("2026-07-10"), 30m, 1),
            new(last, Date("2026-04-12"), 30m, 2),
            new(first, Date("2026-04-10"), 30m, 3),
            new(middle, Date("2026-05-10"), 30m, 4),
            new(middle, Date("2026-06-10"), 30m, 5)
        ];

        var pattern = Assert.Single(Detect(entries));

        Assert.Equal(first, pattern.Result.Name);
        Assert.Equal([3L, 4L, 5L, 1L], pattern.Result.Entries.Select(x => x.EntryId));
    }

    private static List<RecurringPattern> Detect(RecurringEntry[] entries, bool isIncome = false) =>
        RecurringPatternDetector.Detect(entries, _asOf, isIncome);

    private static RecurringEntry[] Purchases(string merchant, params (string Date, decimal Amount)[] purchases) =>
        purchases.Select((x, index) => new RecurringEntry(merchant, Date(x.Date), x.Amount, index + 1)).ToArray();

    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}