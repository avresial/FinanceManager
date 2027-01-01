using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IWealthHistoryService
{
    Task<WealthHistory> GetWealthHistory(int userId, CancellationToken cancellationToken = default);
}