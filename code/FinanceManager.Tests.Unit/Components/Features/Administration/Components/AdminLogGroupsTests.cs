using FinanceManager.Components.Features.Administration.Components;
using FinanceManager.Domain.Administration.Logging;

namespace FinanceManager.Tests.Unit.Components.Features.Administration.Components;

[Trait("Category", "Unit")]
public class AdminLogGroupsTests
{
    [Fact]
    public void Create_GroupsExactMessagesBySeverityAndCategory()
    {
        var entry = Entry(1);
        var groups = AdminLogGroups.Create([
            entry,
            entry with { Id = 2, Exception = "A different trace" },
            entry with { Id = 3, Message = "Retry 2" },
            entry with { Id = 4, Category = "OtherWorker" },
            entry with { Id = 5, Level = LogSeverity.Critical },
            entry with { Id = 6, Message = "retry 1" }
        ]);

        Assert.Equal([2, 1, 1, 1, 1], groups.Select(group => group.Count));
        Assert.Equal([2, 1], groups[0].Select(item => item.Id));
    }

    [Fact]
    public void Create_OrdersGroupsByCountThenLastSeenAndOccurrencesNewestFirst()
    {
        var entry = Entry(1);
        var groups = AdminLogGroups.Create([
            entry with { Id = 4, Message = "A newer singleton", TimestampUtc = entry.TimestampUtc.AddDays(1) },
            entry with { Id = 3 },
            entry with { Id = 5, Message = "A singleton" },
            entry with { Id = 2, TimestampUtc = entry.TimestampUtc.AddHours(1) },
            entry
        ]);

        Assert.Equal([2, 3, 1], groups[0].Select(item => item.Id));
        Assert.Equal([4, 5], groups.Skip(1).Select(group => group[0].Id));
    }

    private static LogEntryDto Entry(int id) =>
        new(id, new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc),
            LogSeverity.Error, "Worker", "Retry 1", null, null, null);
}