using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface INetWorthService
{
    Task<decimal?> GetNetWorth(int userId, Currency currency, DateTime date);
    Task<List<TimeSeriesModel>> GetNetWorthSeries(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null);
    Task<Dictionary<DateTime, decimal>> GetNetWorth(int userId, Currency currency, DateTime start, DateTime end);
}