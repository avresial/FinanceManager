using FinanceManager.Domain.Administration.Logging;

namespace FinanceManager.Components.Features.Administration.Components;

internal static class AdminLogGroups
{
    internal static IReadOnlyList<IReadOnlyList<LogEntryDto>> Create(IEnumerable<LogEntryDto> entries) =>
        entries.GroupBy(entry => (entry.Level, entry.Category, entry.Message))
            .Select(group => group.OrderByDescending(entry => entry.TimestampUtc).ThenByDescending(entry => entry.Id).ToArray())
            .OrderByDescending(group => group.Length)
            .ThenByDescending(group => group[0].TimestampUtc)
            .ThenByDescending(group => group[0].Id)
            .ToArray();
}