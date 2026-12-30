using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Shared;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;

namespace FinanceManager.Application.MoneyFlow.Assets;

public class AssetsService(IEnumerable<IAssetsServiceTyped> typedAssetServices) : IAssetsService
{
    public Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken = default) =>
        GetEndAssetsDistribution(userId, currency, asOfDate, cancellationToken, null);

    internal async Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken, DashboardCashReads? cashReads)
    {
        List<NameValueResult> perType = [];
        List<NameValueResult> perPosition = [];
        foreach (var service in typedAssetServices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var distribution = await (service is AssetsServiceCurrency cash
                ? cash.GetEndAssetsDistribution(userId, currency, asOfDate, cancellationToken, cashReads)
                : service.GetEndAssetsDistribution(userId, currency, asOfDate, cancellationToken));
            perType.AddRange(distribution.PerType);
            perPosition.AddRange(distribution.PerPosition);
        }

        return new(perType, perPosition);
    }

    public async Task<bool> HasAssets(int userId)
    {
        foreach (var service in typedAssetServices)
            if (await service.HasAssets(userId))
                return true;

        return false;
    }
    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerPosition(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var service in typedAssetServices)
            await foreach (var result in service.GetEndAssetsPerPosition(userId, currency, asOfDate))
                yield return result;
    }
    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerType(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var service in typedAssetServices)
            await foreach (var result in service.GetEndAssetsPerType(userId, currency, asOfDate))
                yield return result;
    }

    public Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end) =>
        GetAssetsTimeSeries(start, end, (service, cutoff) => service.GetAssetsTimeSeries(userId, currency, start, cutoff));

    public Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end, InvestmentType investmentType) =>
        GetAssetsTimeSeries(start, end, (service, cutoff) => service.GetAssetsTimeSeries(userId, currency, start, cutoff, investmentType));

    private async Task<List<TimeSeriesModel>> GetAssetsTimeSeries(DateTime start, DateTime end,
        Func<IAssetsServiceTyped, DateTime, Task<List<TimeSeriesModel>>> read)
    {
        if (start == default) return [];
        if (end > DateTime.UtcNow) end = DateTime.UtcNow;

        Dictionary<DateTime, TimeSeriesModel> totals = [];
        foreach (var service in typedAssetServices)
        {
            foreach (var point in await read(service, end))
            {
                var date = point.DateTime.Date;
                if (!totals.TryGetValue(date, out var total))
                    totals[date] = total = new TimeSeriesModel(date, 0m);
                total.Value += point.Value;
                total.IsPriced &= point.IsPriced;
                if (point.MissingBonds.Count > 0)
                    total.MissingBonds = [.. total.MissingBonds.Concat(point.MissingBonds).Distinct()];
            }
        }
        if (totals.Count == 0) return [];

        var closingBalances = new List<(DateTime, TimeSeriesModel)>();
        var last = new TimeSeriesModel(start, 0m);
        for (var date = start.Date; date <= end.Date; date = date.AddDays(1))
        {
            last = totals.GetValueOrDefault(date, last);
            closingBalances.Add((date, last));
        }
        return TimeBucketService.Get(closingBalances).OrderByDescending(b => b.Date)
            .Select(b => new TimeSeriesModel(b.Date, b.Objects[^1].Value) { IsPriced = b.Objects[^1].IsPriced, MissingBonds = b.Objects[^1].MissingBonds }).ToList();
    }

    public async Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerGroup(int userId, Currency currency, DateTime asOfDate)
    {
        List<UnrealizedGainLossResult> results = [];
        foreach (var service in typedAssetServices)
            results.AddRange(await service.GetUnrealizedGainLossPerGroup(userId, currency, asOfDate));

        return results.OrderByDescending(x => x.UnrealizedGainLoss).ToList();
    }

    public async Task<List<UnrealizedGainLossInstrumentResult>> GetUnrealizedGainLossPerInstrument(int userId, Currency currency, DateTime asOfDate)
    {
        List<UnrealizedGainLossInstrumentResult> results = [];
        foreach (var service in typedAssetServices)
            results.AddRange(await service.GetUnrealizedGainLossPerInstrument(userId, currency, asOfDate));

        return results.OrderByDescending(x => x.UnrealizedGainLoss).ToList();
    }
}