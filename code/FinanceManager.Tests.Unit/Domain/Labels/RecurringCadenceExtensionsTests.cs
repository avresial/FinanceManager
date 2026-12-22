using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Tests.Unit.Domain.Labels;

[Trait("Category", "Unit")]
public class RecurringCadenceExtensionsTests
{
    [Theory]
    [InlineData(RecurringCadence.Weekly, 1, "2026-02-07")]
    [InlineData(RecurringCadence.Monthly, 1, "2026-02-28")]
    [InlineData(RecurringCadence.Monthly, 2, "2026-03-31")]
    [InlineData(RecurringCadence.Monthly, -1, "2025-12-31")]
    [InlineData(RecurringCadence.Quarterly, 1, "2026-04-30")]
    [InlineData(RecurringCadence.Annual, 1, "2027-01-31")]
    public void Advance_MovesByWholePeriodsFromTheGivenDate(RecurringCadence cadence, int periods, string expected) =>
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), cadence.Advance(new DateTime(2026, 1, 31), periods));
}