using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Administration.Repositories;

public class ActiveUsersRepository(AppDbContext context) : IActiveUsersRepository
{
    public async Task Add(int userId, DateOnly dateOnly)
    {
        if (await Get(userId, dateOnly) is not null) return;

        await context.ActiveUsers.AddAsync(new ActiveUser()
        {
            UserId = userId,
            LoginTime = dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
        });

        await context.SaveChangesAsync();
    }

    public Task<ActiveUser?> Get(int userId, DateOnly dateOnly) =>
        context.ActiveUsers.FirstOrDefaultAsync(x => x.UserId == userId && x.LoginTime.Date == dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    public Task<int> GetActiveUsersCount(DateOnly dateOnly) =>
        context.ActiveUsers.CountAsync(x => x.LoginTime.Date == dateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    public async Task<IEnumerable<(DateOnly, int)>> GetActiveUsersCount(DateOnly dateStart, DateOnly dateEnd)
    {
        if (dateStart > dateEnd) return [];

        var counts = await QueryDailyCounts(dateStart, dateEnd)
            .ToDictionaryAsync(day => DateOnly.FromDateTime(day.Key), day => day.Value);

        return Enumerable.Range(dateStart.DayNumber, dateEnd.DayNumber - dateStart.DayNumber + 1)
            .Select(DateOnly.FromDayNumber)
            .Select(day => (day, counts.GetValueOrDefault(day)))
            .ToArray();
    }

    internal IQueryable<KeyValuePair<DateTime, int>> QueryDailyCounts(DateOnly dateStart, DateOnly dateEnd)
    {
        var startUtc = dateStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var logins = context.ActiveUsers.Where(login => login.LoginTime >= startUtc);
        if (dateEnd < DateOnly.MaxValue)
        {
            var endUtc = dateEnd.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            logins = logins.Where(login => login.LoginTime < endUtc);
        }

        return logins.GroupBy(login => login.LoginTime.Date)
            .Select(day => new KeyValuePair<DateTime, int>(day.Key, day.Count()));
    }

    public async Task<IReadOnlyDictionary<int, DateTime>> GetLastLoginTimes(IReadOnlyCollection<int> userIds)
    {
        if (userIds.Count == 0) return new Dictionary<int, DateTime>();

        var lastLogins = await context.ActiveUsers
            .Where(x => userIds.Contains(x.UserId))
            .GroupBy(x => x.UserId)
            .Select(g => new { UserId = g.Key, LastLoginTime = g.Max(x => x.LoginTime) })
            .ToListAsync();

        return lastLogins.ToDictionary(x => x.UserId, x => x.LastLoginTime);
    }
}