using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface IAssetsService
{
    Task<bool> HasAssets(int userId);
    IAsyncEnumerable<NameValueResult> GetEndAssetsPerPosition(int userId, Currency currency, DateTime asOfDate);
    IAsyncEnumerable<NameValueResult> GetEndAssetsPerType(int userId, Currency currency, DateTime asOfDate);
    /// <summary>Composes both projections sequentially. Implementations can share operation-local inputs.</summary>
    async Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken = default)
    {
        var perType = await GetEndAssetsPerType(userId, currency, asOfDate).ToListAsync(cancellationToken);
        var perPosition = await GetEndAssetsPerPosition(userId, currency, asOfDate).ToListAsync(cancellationToken);
        return new(perType, perPosition);
    }
    Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end);
    Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end, InvestmentType investmentType);
    Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerGroup(int userId, Currency currency, DateTime asOfDate);
    Task<List<UnrealizedGainLossInstrumentResult>> GetUnrealizedGainLossPerInstrument(int userId, Currency currency, DateTime asOfDate);
}