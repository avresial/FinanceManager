using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IBalanceService
{
    Task<List<TimeSeriesModel>> GetInflow(int userId, Currency currency, DateTime start, DateTime end);

    Task<List<TimeSeriesModel>> GetOutflow(int userId, Currency currency, DateTime start, DateTime end);

    /// <summary>Adds the codes of any flows omitted for missing rates to the caller's optional set.</summary>
    Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default);

    Task<List<TimeSeriesModel>> GetCapital(int userId, Currency currency, DateTime start, DateTime end);

    Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default);
}