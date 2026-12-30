using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface ISavingsRateService
{
    IAsyncEnumerable<SavingsRate> GetSavingsRate(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SavingsRate>> GetMonthlySavingsRates(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default);
}