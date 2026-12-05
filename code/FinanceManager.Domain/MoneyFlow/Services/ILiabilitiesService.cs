using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface ILiabilitiesService
{
    Task<bool> HasLiabilities(int userId);
    IAsyncEnumerable<NameValueResult> GetEndLiabilitiesPerPosition(int userId, DateTime start, DateTime end);
    IAsyncEnumerable<NameValueResult> GetEndLiabilitiesPerType(int userId, DateTime start, DateTime end);
    IAsyncEnumerable<TimeSeriesModel> GetLiabilitiesTimeSeries(int userId, DateTime start, DateTime end);
}