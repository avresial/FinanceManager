using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IInvestmentRateService
{
    IAsyncEnumerable<InvestmentRate> GetInvestmentRate(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InvestmentRate>> GetMonthlyInvestmentRates(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default);
}