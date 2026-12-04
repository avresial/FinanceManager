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
    public async Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken = default)
    {
        List<NameValueResult> perType = [];
        List<NameValueResult> perAccount = [];
        foreach (var service in typedAssetServices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var distribution = await service.GetEndAssetsDistribution(userId, currency, asOfDate, cancellationToken);
            perType.AddRange(distribution.PerType);
            perAccount.AddRange(distribution.PerAccount);
        }

        return new(perType, perAccount);
    }

    public async Task<bool> IsAnyAccountWithAssets(int userId)
    {
        foreach (var service in typedAssetServices)
            if (await service.IsAnyAccountWithAssets(userId))
                return true;

        return false;
    }
    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerAccount(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var service in typedAssetServices)
            await foreach (var result in service.GetEndAssetsPerAccount(userId, currency, asOfDate))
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
            .Select(b => new TimeSeriesModel(b.Date, b.Objects[^1].Value) { IsPriced = b.Objects[^1].IsPriced }).ToList();
    }

    public async Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerAccount(int userId, Currency currency, DateTime asOfDate)
    {
        List<UnrealizedGainLossResult> results = [];
        foreach (var service in typedAssetServices)
            results.AddRange(await service.GetUnrealizedGainLossPerAccount(userId, currency, asOfDate));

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