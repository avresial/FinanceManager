using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using System.Globalization;
using System.Text.Json;

namespace FinanceManager.Tests.Unit.Domain.Entities.Bonds;

[Collection("Domain")]
[Trait("Category", "Unit")]
public class BondEntryTests
{
    [Fact]
    public void GetClosingPrice_MatchesDailyHistoryIncludingSerializedScale()
    {
        var anchor = new DateOnly(2020, 2, 29);
        var random = new Random(1522);
        foreach (int periods in new[] { 1, 10, 120 })
        {
            var methods = Enumerable.Range(1, periods).Select(i => new BondCalculationMethod
            {
                Id = i,
                DateOperator = DateOperator.UntilDate,
                DateValue = anchor.AddMonths(120 * i / periods).ToString(BondCalculationMethod.DateFormat, CultureInfo.InvariantCulture),
                Rate = random.Next(-200000, 200000) / 1000000m,
            }).Reverse().ToArray();
            var details = new BondDetails("Test", "Issuer", anchor, anchor.AddYears(10), [.. methods], unitValue: 103.120m);

            foreach (decimal units in new[] { 0m, 0.01m, 12345.670m, -11.23m, 0.000000000001m, 1000000000000000000000m })
                foreach (int day in new[] { 0, 1, 364, 365, 366, 729, 730, 731, 3652, 4000 })
                {
                    var date = anchor.AddDays(day);
                    var expected = BondEntry.GetPrice(anchor, units, date, details).GetValueOrDefault(date);
                    var actual = BondEntry.GetClosingPrice(anchor, units, date, details);
                    Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
                }
        }
    }

    [Fact]
    public void GetClosingPrice_MatchesDailyHistoryForMalformedAndExtremeDefinitions()
    {
        var anchor = new DateOnly(2024, 2, 29);
        var valid = new BondCalculationMethod { Id = 1, DateOperator = DateOperator.UntilDate, DateValue = "2024-12-31", Rate = 0.0365m };
        var duplicate = new BondCalculationMethod { Id = 2, DateOperator = DateOperator.UntilDate, DateValue = valid.DateValue, Rate = decimal.MaxValue };
        var malformed = new BondCalculationMethod { Id = 3, DateOperator = DateOperator.UntilDate, DateValue = "invalid", Rate = 1m };
        var unsupported = new BondCalculationMethod { Id = 4, DateOperator = (DateOperator)999, DateValue = valid.DateValue, Rate = 1m };

        foreach (BondCalculationMethod[] methods in new[] { new[] { duplicate, malformed, valid }, new[] { unsupported }, Array.Empty<BondCalculationMethod>() })
            foreach (decimal unitValue in new[] { 1m, decimal.MaxValue / 2m })
                foreach (var date in new[] { anchor, anchor.AddDays(1), anchor.AddYears(2) })
                {
                    var details = new BondDetails("Test", "Issuer", anchor, anchor.AddYears(2), [.. methods], unitValue: unitValue);
                    decimal expected = 0m;
                    var expectedError = Record.Exception(() => expected = BondEntry.GetPrice(anchor, 2m, date, details).GetValueOrDefault(date));
                    decimal actual = 0m;
                    var actualError = Record.Exception(() => actual = BondEntry.GetClosingPrice(anchor, 2m, date, details));
                    Assert.Equal(expectedError?.GetType(), actualError?.GetType());
                    Assert.Equal(expected, actual);
                }
    }

    [Fact]
    public void Update_ShouldUpdatePropertiesCorrectly()
    {
        // Arrange
        var entry = new BondEntry(1, DateTime.Now, 10m, 1);
        var updateEntry = new BondEntry(1, DateTime.Now.AddDays(1), 20m, 2);

        // Act
        entry.Update(updateEntry);

        // Assert
        Assert.Equal(updateEntry.PostingDate, entry.PostingDate);
        Assert.Equal(updateEntry.ValueChange, entry.ValueChange);
        Assert.Equal(updateEntry.BondDetailsId, entry.BondDetailsId);
    }

    [Fact]
    public void Update_ShouldKeepTheDescriptionOfTheUpdatedEntry()
    {
        var entry = new BondEntry(1, DateTime.Now, 10m, 1) { Description = "old" };
        var updateEntry = new BondEntry(1, DateTime.Now, 10m, 1) { Description = "new" };

        entry.Update(updateEntry);

        Assert.Equal("new", entry.Description);

        entry.Update(new BondEntry(1, DateTime.Now, 10m, 1));

        Assert.Equal(string.Empty, entry.Description);
    }

    [Fact]
    public void GetCopy_ShouldKeepDescriptionAndLabelsWithoutSharingThem()
    {
        var label = new FinanceManager.Domain.Labels.Entities.FinancialLabel { Id = 5, Name = "Savings" };
        var entry = new BondEntry(2, new DateTime(2026, 1, 1), 10m, 3) { Description = "Quarterly top-up", Labels = [label] };

        var copy = entry.GetCopy();
        copy.Description = "changed";
        copy.Labels.Clear();

        Assert.NotSame(entry, copy);
        Assert.Equal((entry.EntryId, entry.PostingDate, entry.ValueChange, entry.BondDetailsId),
            (copy.EntryId, copy.PostingDate, copy.ValueChange, copy.BondDetailsId));
        Assert.Equal("Quarterly top-up", entry.Description);
        Assert.Single(entry.Labels);
    }

    [Fact]
    public void GetPrice_ShouldReturnCorrectValues()
    {
        // Arrange
        var postingDate = new DateTime(2023, 1, 1);
        var entry = new BondEntry(1, postingDate, 100m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0.0365m // 3.65%
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod],
            unitValue: 1m
        );

        var targetDate = DateOnly.FromDateTime(postingDate.AddDays(2));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        // Assert

        Assert.Equal(3, result.Count);
        Assert.Equal(100m, result[DateOnly.FromDateTime(postingDate)]);
        Assert.Equal(100.01m, result[DateOnly.FromDateTime(postingDate.AddDays(1))]);
    }

    [Fact]
    public void GetPrice_AfterTheFinalCalculationPeriod_ShouldCarryTheLastAccruedValueForward()
    {
        var anchor = new DateOnly(2023, 1, 1);
        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            anchor,
            anchor.AddDays(2),
            [new BondCalculationMethod { Id = 1, DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate, DateValue = "2023-01-03", Rate = 0.0365m }],
            unitValue: 1m
        );

        // The range crosses a 365-day capitalization boundary after maturity, which must not change the value.
        var result = BondEntry.GetPrice(anchor, 100m, anchor.AddDays(800), bondDetails);

        Assert.Equal(801, result.Count);
        Assert.Equal(100.01m, result[anchor.AddDays(1)]);
        Assert.All(result.Where(x => x.Key >= anchor.AddDays(2)), x => Assert.Equal(100.02m, x.Value));
    }

    [Fact]
    public void GetPrice_MethodsWithUnsupportedDateOperator_ShouldLeaveLaterDaysUnpriced()
    {
        var anchor = new DateOnly(2023, 1, 1);
        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            anchor,
            anchor.AddYears(1),
            [new BondCalculationMethod { Id = 1, DateOperator = (FinanceManager.Domain.Shared.DateOperator)99, DateValue = "2030-01-01", Rate = 0.0365m }]
        );

        var result = BondEntry.GetPrice(anchor, 1m, anchor.AddDays(10), bondDetails);

        Assert.Equal(anchor, Assert.Single(result).Key);
    }

    [Fact]
    public void GetPrice_ScheduleExpiredBeforeAnyAccrual_ShouldKeepTheUnitValue()
    {
        var anchor = new DateOnly(2023, 1, 1);
        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            anchor.AddYears(-1),
            anchor,
            [new BondCalculationMethod { Id = 1, DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate, DateValue = "2022-12-01", Rate = 0.0365m }]
        );

        var result = BondEntry.GetPrice(anchor, 2m, anchor.AddDays(10), bondDetails);

        Assert.Equal(200m, result[anchor.AddDays(10)]);
    }

    [Fact]
    public void GetPrice_ShouldApplyUnitValueMultiplier()
    {
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 10m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0m
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod],
            unitValue: 100m
        );

        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, DateOnly.FromDateTime(postingDate), bondDetails);

        Assert.Equal(1000m, result[DateOnly.FromDateTime(postingDate)]);
    }

    [Fact]
    public void GetPrice_LeapYear_ShouldHandleCapitalizationCorrectly()
    {
        // Arrange - Start in leap year 2024
        var postingDate = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 1000m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2026-01-01",
            Rate = 0.0365m // 3.65%
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(3)),
            [calculationMethod],
            unitValue: 1m
        );

        // Target date is after 365 days (should capitalize even though 2024 is leap year)
        var targetDate = DateOnly.FromDateTime(postingDate.AddDays(365));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        // Assert - Should capitalize after exactly 365 days
        Assert.Equal(366, result.Count); // 366 days (0 through 365)
        var capitalizedValue = result[DateOnly.FromDateTime(postingDate.AddDays(365))];

        // After 365 days at 3.65% daily rate, should be close to 1036.5 (with compound on day 365)
        Assert.True(capitalizedValue > 1036m && capitalizedValue < 1037m,
            $"Expected capitalized value around 1036.5, got {capitalizedValue}");
    }

    [Fact]
    public void GetPrice_RateChangeMidPeriod_ShouldUseCorrectRate()
    {
        // Arrange
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 1000m, 1);

        // First rate applies until July 1, 2023
        var calculationMethod1 = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2023-07-01",
            Rate = 0.0365m // 3.65%
        };

        // Second rate applies until end of period
        var calculationMethod2 = new BondCalculationMethod
        {
            Id = 2,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0.0500m // 5%
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod1, calculationMethod2],
            unitValue: 1m
        );

        var beforeRateChange = DateOnly.FromDateTime(new DateTime(2023, 6, 30, 0, 0, 0, DateTimeKind.Utc));
        var afterRateChange = DateOnly.FromDateTime(new DateTime(2023, 7, 2, 0, 0, 0, DateTimeKind.Utc));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, afterRateChange, bondDetails);

        // Assert - Should have values for all days
        Assert.True(result.ContainsKey(beforeRateChange));
        Assert.True(result.ContainsKey(afterRateChange));

        // Value should continue to grow (no drop at rate change)
        Assert.True(result[afterRateChange] > result[beforeRateChange]);
    }

    [Fact]
    public void GetPrice_MultiYearPeriod_ShouldMaintainPrecision()
    {
        // Arrange - Test 5 year period to verify no significant rounding errors
        var postingDate = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 10000m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2026-01-01",
            Rate = 0.05m // 5%
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(5)),
            [calculationMethod],
            unitValue: 1m
        );

        var targetDate = DateOnly.FromDateTime(postingDate.AddYears(5));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        // Assert - After 5 years with 5% annual compound interest
        // Expected: 10000 * (1.05)^5 ≈ 12762.82
        var finalValue = result[targetDate];
        Assert.True(finalValue > 12750m && finalValue < 12775m,
            $"Expected value around 12762, got {finalValue}");

        // Verify monotonically increasing (no calculation errors causing drops)
        var dates = result.Keys.OrderBy(k => k).ToList();
        for (int i = 1; i < dates.Count; i++)
        {
            Assert.True(result[dates[i]] >= result[dates[i - 1]],
                $"Value decreased from {result[dates[i - 1]]} to {result[dates[i]]} at day {i}");
        }
    }

    [Fact]
    public void GetPrice_NegativeValueChange_ShouldCalculateFromNegativeCapital()
    {
        // Arrange - Bond redemption (selling/withdrawing)
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, -500m, 1); // Negative value change

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0.0365m
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod],
            unitValue: 1m
        );

        var targetDate = DateOnly.FromDateTime(postingDate.AddDays(10));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        // Assert - Should grow from -500 (becoming more negative)
        Assert.Equal(-500m, result[DateOnly.FromDateTime(postingDate)]);
        var dayOneValue = result[DateOnly.FromDateTime(postingDate.AddDays(1))];

        // Negative capital should grow more negative with interest
        Assert.True(dayOneValue < -500m, $"Expected value more negative than -500, got {dayOneValue}");
    }

    [Fact]
    public void GetPrice_SameDayEntry_ShouldReturnSingleDay()
    {
        // Arrange - Entry where target date equals posting date
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 1000m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0.0365m
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod],
            unitValue: 1m
        );

        var targetDate = DateOnly.FromDateTime(postingDate);

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        // Assert - Should only contain posting date
        Assert.Single(result);
        Assert.Equal(1000m, result[DateOnly.FromDateTime(postingDate)]);
    }

    [Fact]
    public void GetPrice_ZeroInitialValue_ShouldCalculateFromValueChange()
    {
        // Arrange
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 2000m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2024-01-01",
            Rate = 0.04m // 4%
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(1)),
            [calculationMethod],
            unitValue: 1m
        );

        var targetDate = DateOnly.FromDateTime(postingDate.AddDays(100));

        // Act
        var result = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, targetDate, bondDetails);

        Assert.Equal(2000m, result[DateOnly.FromDateTime(postingDate)]);
        Assert.True(result[targetDate] > 2000m);
    }

    [Fact]
    public void GetPrice_ShorterHorizon_ShouldMatchPrefixOfLongerHorizon()
    {
        var postingDate = new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var entry = new BondEntry(1, postingDate, 1000m, 1);

        var calculationMethod = new BondCalculationMethod
        {
            Id = 1,
            DateOperator = FinanceManager.Domain.Shared.DateOperator.UntilDate,
            DateValue = "2026-01-01",
            Rate = 0.0365m
        };

        var bondDetails = new BondDetails(
            "Test Bond",
            "Issuer",
            DateOnly.FromDateTime(postingDate),
            DateOnly.FromDateTime(postingDate.AddYears(4)),
            [calculationMethod],
            unitValue: 1m
        );

        var shortHorizon = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, DateOnly.FromDateTime(postingDate.AddDays(370)), bondDetails);
        var longHorizon = BondEntry.GetPrice(DateOnly.FromDateTime(postingDate), entry.ValueChange, DateOnly.FromDateTime(postingDate.AddDays(800)), bondDetails);

        Assert.True(longHorizon.Count >= shortHorizon.Count,
            $"Expected longer horizon to have at least {shortHorizon.Count} entries, got {longHorizon.Count}.");

        foreach (var (date, value) in shortHorizon)
        {
            Assert.True(longHorizon.TryGetValue(date, out var longValue), $"Date {date} missing from longer horizon.");
            Assert.True(longValue == value, $"Value mismatch on {date}: expected {value}, got {longValue}.");
        }
    }
}