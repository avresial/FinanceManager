using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IAssetAppreciationService
{
    Task<IReadOnlyList<AssetAppreciationGroup>> GetByCurrencyAsync(
        int userId, TransactionKind kind, DateTime asOf, IReadOnlySet<string> currencies, CancellationToken ct = default);
}