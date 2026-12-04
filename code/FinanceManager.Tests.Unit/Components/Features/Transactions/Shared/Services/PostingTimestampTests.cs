using FinanceManager.Components.Features.Transactions.Shared.Services;
using Xunit;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Shared.Services;

public class PostingTimestampTests
{
    // Both occurrences of Warsaw's repeated 02:xx hour on the 2026 DST fall-back, plus an ordinary instant; under
    // TZ=Europe/Warsaw the first two show the same wall-clock time, which a rebuild from the wall clock cannot tell apart.
    [Theory]
    [InlineData("2026-10-25T00:30:00.500Z")]
    [InlineData("2026-10-25T01:30:00.500Z")]
    [InlineData("2026-11-23T10:15:30.500Z")]
    public void FromEdit_UnchangedTime_KeepsTheStoredInstant(string storedUtc)
    {
        var stored = DateTime.Parse(storedUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var shown = stored.ToLocalTime();

        var sent = PostingTimestamp.FromEdit(shown.Date, new TimeSpan(shown.Hour, shown.Minute, shown.Second), stored);

        Assert.Equal(stored, sent);
        Assert.Equal(DateTimeKind.Utc, sent.Kind);
    }

    [Fact]
    public void FromEdit_ChangedTime_SendsThePickedLocalTime()
    {
        var stored = new DateTime(2026, 11, 23, 10, 15, 30, DateTimeKind.Utc);
        var shown = stored.ToLocalTime();

        var sent = PostingTimestamp.FromEdit(shown.Date, new TimeSpan(shown.Hour, shown.Minute + 1, 0), stored);

        Assert.Equal(DateTimeKind.Local, sent.Kind);
        Assert.Equal(new TimeSpan(shown.Hour, shown.Minute + 1, 0), sent.TimeOfDay);
    }
}