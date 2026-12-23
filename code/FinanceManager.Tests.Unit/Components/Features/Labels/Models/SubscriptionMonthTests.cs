using FinanceManager.Components.Features.Labels.Models;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Tests.Unit.Components.Features.Labels.Models;

[Trait("Category", "Unit")]
public class SubscriptionMonthTests
{
    private static readonly DateOnly _today = new(2026, 7, 15);

    [Fact]
    public void Build_PastMonth_ShowsRecordedDatesAndAmountsOnly()
    {
        var netflix = Subscription("Netflix", RecurringCadence.Monthly, lastAmount: 67m,
            charges: [new(new(2026, 5, 29), 60m, "PLN"), new(new(2026, 6, 28), 67m, "PLN")]);

        var month = SubscriptionMonth.Build([netflix], new CalendarMonth(2026, 5), _today, "PLN");

        var payment = Assert.Single(month.Payments);
        Assert.Equal(new DateOnly(2026, 5, 29), payment.Date);
        Assert.Equal(60m, payment.Amount);
        Assert.True(payment.IsCharged);
        Assert.True(month.IsPast);
    }

    [Fact]
    public void Build_CurrentMonth_SplitsChargedAndUpcoming()
    {
        var rent = Subscription("Rent", RecurringCadence.Monthly, lastAmount: 1_000m, charges: [new(new(2026, 7, 4), 1_000m, "PLN")]);
        var netflix = Subscription("Netflix", RecurringCadence.Monthly, lastAmount: 67m, charges: [new(new(2026, 6, 28), 67m, "PLN")]);

        var month = SubscriptionMonth.Build([netflix, rent], CalendarMonth.Of(_today), _today, "PLN");

        Assert.Equal(["Rent", "Netflix"], month.Payments.Select(x => x.Subscription.Name));
        Assert.Equal(1_000m, month.ChargedTotal);
        Assert.Equal(67m, month.UpcomingTotal);
        Assert.Equal(1_067m, month.Total);
    }

    [Theory]
    [InlineData(2026, 7, "31")]
    [InlineData(2026, 9, "30")]
    [InlineData(2026, 10, "31")]
    [InlineData(2027, 2, "28")]
    public void Build_MonthlyPaymentOnThe31st_KeepsItsDayAfterShorterMonths(int year, int monthNumber, string expectedDays)
    {
        var subscription = Subscription("Hosting", RecurringCadence.Monthly, last: new(2026, 5, 31));

        Assert.Equal(expectedDays, Days(SubscriptionMonth.Build([subscription], new CalendarMonth(year, monthNumber), _today, "PLN")));
    }

    [Theory]
    [InlineData(RecurringCadence.Weekly, 8, "7,14,21,28")]
    [InlineData(RecurringCadence.Quarterly, 8, "")]
    [InlineData(RecurringCadence.Quarterly, 10, "17")]
    [InlineData(RecurringCadence.Annual, 10, "")]
    public void Build_FutureMonth_FollowsTheCadence(RecurringCadence cadence, int monthNumber, string expectedDays)
    {
        var subscription = Subscription("Pass", cadence, last: cadence.Advance(new(2026, 7, 17), -1));

        Assert.Equal(expectedDays, Days(SubscriptionMonth.Build([subscription], new CalendarMonth(2026, monthNumber), _today, "PLN")));
    }

    [Fact]
    public void Build_AnnualPayment_ReturnsAYearLater()
    {
        var subscription = Subscription("Insurance", RecurringCadence.Annual, last: new(2025, 7, 17));

        Assert.Equal("17", Days(SubscriptionMonth.Build([subscription], new CalendarMonth(2027, 7), _today, "PLN")));
    }

    [Fact]
    public void Build_DueTodayAndNotChargedYet_ShowsItAsExpectedToday()
    {
        var subscription = Subscription("iCloud", RecurringCadence.Monthly, charges: [new(new(2026, 6, 15), 15m, "PLN")]);

        var payment = Assert.Single(SubscriptionMonth.Build([subscription], CalendarMonth.Of(_today), _today, "PLN").Payments);

        Assert.Equal(_today, payment.Date);
        Assert.False(payment.IsCharged);
    }

    [Theory]
    [InlineData(1, "31")]
    [InlineData(2, "28")]
    [InlineData(3, "31")]
    public void Build_DueTodayOnTheLastDayOfAMonth_IsShownAndKeepsItsDay(int monthNumber, string expectedDays)
    {
        // The server's next date is 28 Feb here, which no longer says that the payment is due on the 31st.
        var subscription = Subscription("Hosting", RecurringCadence.Monthly, charges: [new(new(2026, 12, 31), 15m, "PLN")]);
        subscription.NextExpectedChargeDate = new(2027, 2, 28);

        Assert.Equal(expectedDays, Days(SubscriptionMonth.Build([subscription], new CalendarMonth(2027, monthNumber), new(2027, 1, 31), "PLN")));
    }

    [Fact]
    public void Build_ChargedToday_IsNotExpectedAgainToday()
    {
        var subscription = Subscription("iCloud", RecurringCadence.Monthly, charges: [new(new(2026, 7, 15), 15m, "PLN")]);

        Assert.True(Assert.Single(SubscriptionMonth.Build([subscription], CalendarMonth.Of(_today), _today, "PLN").Payments).IsCharged);
    }

    [Fact]
    public void Build_MissedPayment_IsNotShownInThePast()
    {
        var subscription = Subscription("Pass", RecurringCadence.Weekly, last: new(2026, 6, 26));

        Assert.Equal("17,24,31", Days(SubscriptionMonth.Build([subscription], CalendarMonth.Of(_today), _today, "PLN")));
    }

    [Fact]
    public void Build_CancelledSubscription_KeepsItsHistoryButExpectsNothing()
    {
        var subscription = Subscription("Gym", RecurringCadence.Monthly, charges: [new(new(2026, 6, 20), 129m, "PLN")]);
        subscription.IsCancelled = true;

        Assert.Empty(SubscriptionMonth.Build([subscription], CalendarMonth.Of(_today), _today, "PLN").Payments);
        Assert.Single(SubscriptionMonth.Build([subscription], new CalendarMonth(2026, 6), _today, "PLN").Payments);
    }

    [Fact]
    public void Totals_LeaveOutMutedAndCancelled()
    {
        var active = Subscription("Netflix", RecurringCadence.Monthly, last: new(2026, 6, 28), lastAmount: 67m);
        var muted = Subscription("Gym", RecurringCadence.Monthly, last: new(2026, 6, 20), lastAmount: 129m);
        muted.IsMuted = true;

        var month = SubscriptionMonth.Build([active, muted], CalendarMonth.Of(_today), _today, "PLN");

        Assert.Equal(2, month.Payments.Count);
        Assert.Equal(67m, month.Total);
    }

    [Fact]
    public void Totals_AddOnlyPaymentsInThePreferredCurrency_AndNameTheOthers()
    {
        var converted = Subscription("Streambox", RecurringCadence.Monthly, last: new(2026, 6, 28), lastAmount: 67m);
        var withoutRate = Subscription("Cloudbox", RecurringCadence.Monthly, last: new(2026, 6, 28), lastAmount: 10m);
        withoutRate.Currency = "USD";
        var muted = Subscription("Gymbox", RecurringCadence.Monthly, last: new(2026, 6, 28), lastAmount: 5m);
        muted.Currency = "EUR";
        muted.IsMuted = true;

        var month = SubscriptionMonth.Build([converted, withoutRate, muted], CalendarMonth.Of(_today), _today, "PLN");

        Assert.Equal(67m, month.Total);
        Assert.Equal("USD", month.LeftOutCurrencies);
        Assert.Equal("67.00 PLN + 10.00 USD", month.FormatTotal(month.Payments));
        Assert.Equal("0.00 PLN", month.FormatTotal(month.Payments.Where(x => !x.IsActive)));
    }

    [Fact]
    public void Build_ConvertedSubscription_CarriesTheOriginalAmountOfEachPayment()
    {
        var subscription = Subscription("Cloudbox", RecurringCadence.Monthly, lastAmount: 41m,
            charges: [new(new(2026, 6, 20), 39m, "PLN", 9.50m)]);
        subscription.Original = new("USD", 10m, 9.50m);

        var charged = Assert.Single(SubscriptionMonth.Build([subscription], new CalendarMonth(2026, 6), _today, "PLN").Payments);
        var expected = Assert.Single(SubscriptionMonth.Build([subscription], CalendarMonth.Of(_today), _today, "PLN").Payments);

        Assert.Equal((39m, 9.50m), (charged.Amount, charged.OriginalAmount));
        Assert.Equal((41m, 10m), (expected.Amount, expected.OriginalAmount));
    }

    [Fact]
    public void Build_UnknownCadenceOrMissingDate_ExpectsNothing()
    {
        var unknown = Subscription("Unknown", (RecurringCadence)99, last: new(2026, 6, 20));
        var undated = Subscription("Undated", RecurringCadence.Monthly);

        Assert.Empty(SubscriptionMonth.Build([unknown, undated], CalendarMonth.Of(_today), _today, "PLN").Payments);
    }

    [Fact]
    public void NextPayments_GivesEachSubscriptionItsFirstExpectedDateFromTodayOn()
    {
        var dueToday = Subscription("iCloud", RecurringCadence.Monthly, last: new(2026, 6, 15));
        var chargedToday = Subscription("Veg box", RecurringCadence.Weekly, charges: [new(new(2026, 7, 15), 59m, "PLN")]);
        var monthsAway = Subscription("Insurance", RecurringCadence.Annual, last: new(2026, 7, 1));
        var cancelled = Subscription("Gym", RecurringCadence.Monthly, last: new(2026, 6, 20));
        cancelled.IsCancelled = true;
        var unknown = Subscription("Unknown", (RecurringCadence)99, last: new(2026, 6, 20));

        var payments = SubscriptionMonth.NextPayments([monthsAway, chargedToday, cancelled, unknown, dueToday], _today);

        Assert.Equal(
            [("iCloud", _today), ("Veg box", new DateOnly(2026, 7, 22)), ("Insurance", new DateOnly(2027, 7, 1))],
            payments.Select(x => (x.Subscription.Name, x.Date)));
        Assert.All(payments, x => Assert.False(x.IsCharged));
    }

    [Fact]
    public void Earliest_IsTheMonthOfTheOldestCharge()
    {
        var subscription = Subscription("Netflix", RecurringCadence.Monthly, charges: [new(new(2025, 11, 28), 60m, "PLN"), new(new(2026, 6, 28), 67m, "PLN")]);

        Assert.Equal(new CalendarMonth(2025, 11), SubscriptionMonth.Earliest([subscription], _today));
        Assert.Equal(CalendarMonth.Of(_today), SubscriptionMonth.Earliest([], _today));
    }

    private static string Days(SubscriptionMonth month) => string.Join(',', month.Payments.Select(x => x.Date.Day));

    private static RecurringTransactionResult Subscription(
        string name,
        RecurringCadence cadence,
        DateTime last = default,
        decimal lastAmount = 15m,
        List<RecurringCharge>? charges = null) =>
        new(name, lastAmount)
        {
            PatternId = Guid.NewGuid(),
            Cadence = cadence,
            LastChargeDate = charges?.Max(x => x.Date) ?? last,
            LastAmount = lastAmount,
            Currency = "PLN",
            Charges = charges ?? []
        };
}