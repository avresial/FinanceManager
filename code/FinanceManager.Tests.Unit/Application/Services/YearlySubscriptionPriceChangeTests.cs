using FinanceManager.Application.Labels.RecurringTransactions;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Tests.Unit.Shared.Time;
using Moq;
using System.Globalization;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>A yearly subscription whose price changed, once its first charge is older than the 25 months analysed for every series.</summary>
[Trait("Category", "Unit")]
public class YearlySubscriptionPriceChangeTests
{
    private const int _userId = 7;
    private const int _pln = 0;
    private const int _usd = 1;

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly List<RecurringSubscription> _stored = [];
    private readonly Mock<IRecurringSubscriptionRepository> _subscriptions = new();

    public YearlySubscriptionPriceChangeTests()
    {
        _subscriptions.Setup(x => x.GetAll(_userId, It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _stored]);
        _subscriptions.Setup(x => x.Save(It.IsAny<IEnumerable<RecurringSubscription>>(), It.IsAny<CancellationToken>()))
            .Callback((IEnumerable<RecurringSubscription> added, CancellationToken _) => _stored.AddRange(added))
            .Returns(Task.CompletedTask);
    }

    [Theory]
    [InlineData(144)]
    [InlineData(96)]
    public async Task AChangedPrice_StaysOneSubscriptionWithItsIdAndChoices_UntilTheNextChargeAndAfterIt(decimal newPrice)
    {
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        var id = Assert.Single(await GetOn("2026-01-10")).PatternId;
        (_stored[0].IsMuted, _stored[0].IsCancelled, _stored[0].IsFlaggedForReview) = (true, true, true);

        Charge("Cloudbox", newPrice, "2026-01-15");
        for (var today = Date("2026-01-15"); today < Date("2027-01-15"); today = today.AddDays(1))
            await AssertKept(today, id, newPrice, previousPrice: 120m);

        Charge("Cloudbox", newPrice, "2027-01-15");
        for (var today = Date("2027-01-15"); today < Date("2028-01-15"); today = today.AddDays(1))
            await AssertKept(today, id, newPrice, previousPrice: newPrice);
    }

    [Theory]
    [InlineData("2026-01-16")]
    [InlineData("2026-02-16")]
    [InlineData("2027-01-14")]
    public async Task CostsChargesAndTheForecast_UseTheNewPrice(string today)
    {
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        Charge("Cloudbox", 144m, "2026-01-15");

        var result = Assert.Single(await GetOn(today));
        var forecast = Assert.Single(await GetForecast(Date(today)));

        Assert.Equal((RecurringCadence.Annual, 12m, 144m, 24m), (result.Cadence, result.MonthlyCost, result.AnnualCost, result.PriceDelta));
        Assert.Equal(Date("2027-01-15"), result.NextExpectedChargeDate);
        Assert.Equal([120m, 120m, 144m], result.Charges.Select(x => x.Amount));
        Assert.Equal((result.PatternId, -12m, -144m, Date("2027-01-15")),
            (forecast.PatternId, forecast.MonthlyAmount, forecast.OccurrenceAmount, forecast.NextExpectedDate));
    }

    // The app was not opened between the charge before the new price and the next one at it, so the row still has the old price.
    [Theory]
    [InlineData("2026-09-01")]
    [InlineData("2027-01-20")]
    public async Task ARowThatStillHasTheOldPrice_IsFound(string today)
    {
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        var id = Assert.Single(await GetOn("2025-02-01")).PatternId;
        _stored[0].IsMuted = true;
        Charge("Cloudbox", 144m, "2026-01-15");
        if (Date(today) > Date("2027-01-15")) Charge("Cloudbox", 144m, "2027-01-15");

        Assert.Equal((id, true), Assert.Single((await GetOn(today)).Select(x => (x.PatternId, x.IsMuted))));
        Assert.Equal((id, 144m), Assert.Single(_stored.Select(x => (x.Id, x.ReferenceAmount!.Value))));
    }

    // With and without a price change, a yearly series ends when its last but one charge leaves the 25 months, however late or
    // early the charges around it were.
    [Theory]
    [InlineData(120, "2024-01-15", "2026-01-15")]
    [InlineData(144, "2024-01-15", "2026-01-15")]
    [InlineData(144, "2024-01-10", "2026-01-20")]
    [InlineData(144, "2024-01-20", "2026-01-10")]
    public async Task AnOverdueSubscription_ExpiresAsOneWithoutAPriceChange(decimal lastPrice, string first, string last)
    {
        Charge("Cloudbox", 120m, "2023-01-15", first, "2025-01-15");
        Charge("Cloudbox", lastPrice, last);

        Assert.Single(await GetOn("2027-02-15"));
        Assert.Empty(await GetOn("2027-02-16"));
    }

    [Fact]
    public async Task AnOverdueSubscription_ExpiresOnTheSameDay_BesideAnotherYearlyPlanOfTheMerchant()
    {
        Charge("Cloudbox", 120m, "2024-01-20", "2025-01-15");
        Charge("Cloudbox", 144m, "2026-01-10");
        Charge("Cloudbox", 500m, "2024-01-25", "2025-01-25", "2026-01-25", "2027-01-25");

        Assert.Equal([144m, 500m], (await GetOn("2027-02-15")).Select(x => x.LastAmount).Order());
        Assert.Equal([500m], (await GetOn("2027-02-16")).Select(x => x.LastAmount));
    }

    // Every charge up to five days from where the one before it points to, over leap days and month ends.
    [Theory]
    [InlineData("2024-01-10", "2025-01-15", "2026-01-20", "2027-01-25")]
    [InlineData("2024-01-20", "2025-01-15", "2026-01-10", "2027-01-15")]
    [InlineData("2024-02-29", "2025-02-28", "2026-02-28", "2027-02-28")]
    [InlineData("2024-02-28", "2025-03-05", "2026-03-10", "2027-03-15")]
    [InlineData("2023-02-24", "2024-02-29", "2025-03-05", "2026-03-10")]
    [InlineData("2025-02-23", "2026-02-28", "2027-02-23", "2028-02-28")]
    [InlineData("2022-12-27", "2024-01-01", "2024-12-27", "2025-12-31")]
    public async Task LateAndEarlyCharges_NeverHideTheSubscription(string first, string second, string changed, string next)
    {
        Charge("Cloudbox", 120m, first, second);
        Charge("Cloudbox", 144m, changed);
        for (var today = Date(changed); today < Date(next); today = today.AddDays(1))
            AssertSingle(today, await GetOn(today));

        Charge("Cloudbox", 144m, next);
        for (var today = Date(next); today < Date(next).AddMonths(12); today = today.AddDays(1))
            AssertSingle(today, await GetOn(today));
        Assert.Single(_stored);
    }

    [Fact]
    public async Task AnotherPlanOfTheMerchant_KeepsItsOwnRowAndResult()
    {
        ChargeMonthly("Cloudbox", 30m, "2023-06-05", "2026-09-01");
        await GetOn("2023-09-01");
        var monthly = Assert.Single(_stored);
        monthly.IsMuted = true;
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        Charge("Cloudbox", 144m, "2026-01-15");

        var results = await GetOn("2026-09-01");

        Assert.Equal([(RecurringCadence.Monthly, true, 25), (RecurringCadence.Annual, false, 3)],
            results.OrderBy(x => x.LastAmount).Select(x => (x.Cadence, x.IsMuted, x.Charges.Count)));
        Assert.Equal(monthly.Id, results.Single(x => x.IsMuted).PatternId);
    }

    [Fact]
    public async Task ARowSavedWithoutAnAmount_StaysWithTheMerchantsOtherSubscription()
    {
        _stored.Add(new RecurringSubscription { UserId = _userId, MerchantKey = "cloudbox", Name = "Cloudbox", IsMuted = true });
        var saved = _stored[0].Id;
        ChargeMonthly("Cloudbox", 30m, "2025-10-05", "2026-09-01");
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        Charge("Cloudbox", 144m, "2026-01-15");

        var results = await GetOn("2026-09-01");

        Assert.Equal([(true, 30m), (false, 144m)], results.OrderBy(x => x.LastAmount).Select(x => (x.IsMuted, x.LastAmount)));
        Assert.Equal(saved, results.Single(x => x.IsMuted).PatternId);
    }

    [Theory]
    // A weekly, monthly and quarterly series that ended, and purchases a year apart that never made a yearly series.
    [InlineData("2024-07-20,2024-07-27,2024-08-03,2024-08-10", 40, "2025-08-10", 40)]
    [InlineData("2024-05-15,2024-06-15,2024-07-15", 40, "2025-07-15", 46)]
    [InlineData("2023-11-15,2024-02-15,2024-05-15", 90, "2025-05-15", 100)]
    [InlineData("2024-01-15", 120, "2025-01-15", 144)]
    [InlineData("2024-01-15,2025-02-10", 120, "2026-02-10", 144)]
    [InlineData("2024-01-15,2025-01-15", 120, "2026-02-10", 144)]
    [InlineData("2024-01-15,2025-01-15", 120, "2026-01-15", 300)]
    public async Task OlderCharges_AddNoOtherSeries(string dates, decimal amount, string lastDate, decimal lastAmount)
    {
        Charge("Example Store", amount, dates.Split(','));
        Charge("Example Store", lastAmount, lastDate);

        Assert.Empty(await GetOn("2026-09-01"));
    }

    // With the purchases of June 2024 the merchant looks regular enough for a price change, but it did not when 119.99 was charged.
    [Fact]
    public async Task OlderPurchases_DoNotMakeAnUncertainPriceChangeCertain()
    {
        Charge("Example Store", 70m, "2023-06-27", "2024-06-28", "2025-07-02");
        Charge("Example Store", 80m, "2024-10-20", "2025-10-19");
        Charge("Example Store", 100m, "2025-07-03");
        Charge("Example Store", 120m, "2026-10-17");

        Assert.DoesNotContain(await GetOn("2026-10-17"), x => x.LastAmount == 120m);
        Assert.DoesNotContain(await GetOn("2026-11-23"), x => x.LastAmount == 120m);
    }

    [Fact]
    public async Task TwoOldPurchasesAndOneInAnotherCurrency_AreNotOneSubscription()
    {
        Charge("Cloudbox", 120m, "2024-01-15", "2025-01-15");
        Charge("Cloudbox", 144m, _usd, "2026-01-15");

        Assert.Empty(await GetOn("2026-09-01"));
    }

    [Fact]
    public async Task YearlyIncome_DoesNotUseTheOlderHistory()
    {
        Charge("Example Employer", -1_200m, "2024-01-15", "2025-01-15");
        Charge("Example Employer", -1_440m, "2026-01-15");

        Assert.Empty(await GetOn("2026-09-01"));
        Assert.Empty(await GetForecast(Date("2026-09-01")));
    }

    [Fact]
    public async Task AMonthlySeries_UsesOnlyTheLast25Months()
    {
        ChargeMonthly("Streambox", 40m, "2022-01-15", "2026-09-01");

        var result = Assert.Single(await GetOn("2026-09-01"));

        Assert.Equal((25, Date("2024-08-15")), (result.Charges.Count, result.Charges[0].Date));
    }

    private async Task AssertKept(DateTime today, Guid id, decimal price, decimal previousPrice)
    {
        var results = await GetOn(today);
        AssertSingle(today, results);
        var result = results[0];
        Assert.Equal((id, price, previousPrice), (result.PatternId, result.LastAmount, result.PreviousAmount));
        Assert.True(result.IsMuted && result.IsCancelled && result.IsFlaggedForReview);
        Assert.Equal((id, price), Assert.Single(_stored.Select(x => (x.Id, x.ReferenceAmount!.Value))));
    }

    private static void AssertSingle(DateTime today, List<RecurringTransactionResult> results) =>
        Assert.True(results.Count == 1, $"{results.Count} subscriptions on {today:yyyy-MM-dd}");

    private RecurringTransactionDetectorService CreateService(DateTime today) =>
        new(_ledger, _subscriptions.Object, Mock.Of<ICurrencyExchangeService>(MockBehavior.Strict), Mock.Of<IExchangeRateRepository>(MockBehavior.Strict), new FakeDateTimeProvider(today));

    private Task<List<RecurringTransactionResult>> GetOn(string today) => GetOn(Date(today));

    private Task<List<RecurringTransactionResult>> GetOn(DateTime today) =>
        CreateService(today).GetRecurringTransactions(_userId, TestContext.Current.CancellationToken);

    private Task<List<RecurringCashFlow>> GetForecast(DateTime today) =>
        CreateService(today).GetRecurringCashFlows(_userId, today, TestContext.Current.CancellationToken);

    private void ChargeMonthly(string merchant, decimal amount, string from, string before)
    {
        for (var date = Date(from); date < Date(before); date = date.AddMonths(1))
            _ledger.Add(_pln, date, -amount, [], merchant, merchant);
    }

    private void Charge(string merchant, decimal amount, params string[] dates) => Charge(merchant, amount, _pln, dates);

    private void Charge(string merchant, decimal amount, int currencyId, params string[] dates)
    {
        foreach (var date in dates)
            _ledger.Add(currencyId, Date(date), -amount, [], merchant, merchant);
    }

    private static DateTime Date(string value) => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}