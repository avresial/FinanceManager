using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface INetWorthService
{
    Task<decimal?> GetNetWorth(int userId, Currency currency, DateTime date);
    Task<TimeSeriesModel> GetNetWorthPoint(int userId, Currency currency, DateTime date);
    Task<List<TimeSeriesModel>> GetNetWorthSeries(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default);
    Task<Dictionary<DateTime, decimal>> GetNetWorth(int userId, Currency currency, DateTime start, DateTime end);
}