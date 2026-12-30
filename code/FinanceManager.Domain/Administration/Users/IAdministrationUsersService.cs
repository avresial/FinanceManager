using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.Charting;

namespace FinanceManager.Domain.Administration.Users;

public interface IAdministrationUsersService
{
    IAsyncEnumerable<ChartEntryModel> GetDailyActiveUsers();
    IAsyncEnumerable<ChartEntryModel> GetNewUsersDaily();
    Task<TrackedMoneySummary> GetTrackedMoneySummary(CancellationToken cancellationToken = default);
    Task<decimal?> GetTotalTrackedMoney(CancellationToken cancellationToken = default);
    IAsyncEnumerable<UserDetails> GetUsers(int recordIndex, int recordsCount);
    Task<int> GetUsersCount();
}