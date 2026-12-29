using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Services;

public class AssetsPageCardsRequestCoordinator(AssetsHttpClient assetsHttpClient)
{
    private readonly Dictionary<(int UserId, int CurrencyId, DateTime Start, DateTime End), Task<List<TimeSeriesModel>>> _timeSeriesRequests = [];

    // Share only overlapping requests. A later visit always starts a fresh request, even for the same context.
    public async Task<List<TimeSeriesModel>> GetFreshTimeSeriesAsync(AssetsPageCardsRefreshContext context)
    {
        var key = (context.UserId, context.CurrencyId, context.StartDateTime.Date, context.EndDateTime);
        Task<List<TimeSeriesModel>> request;
        lock (_timeSeriesRequests)
        {
            if (!_timeSeriesRequests.TryGetValue(key, out request!))
            {
                request = assetsHttpClient.GetAssetsTimeSeries(context.UserId,
                    new Currency { Id = context.CurrencyId }, context.StartDateTime.Date, context.EndDateTime);
                _timeSeriesRequests.Add(key, request);
            }
        }
        try
        {
            return await request;
        }
        finally
        {
            lock (_timeSeriesRequests)
            {
                if (_timeSeriesRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                    _timeSeriesRequests.Remove(key);
            }
        }
    }

    private readonly Dictionary<(int UserId, int CurrencyId, DateTime End), Task<DistributionCardModel>> _distributionRequests = [];

    // Share only overlapping requests; never reuse a completed visit.
    public async Task<DistributionCardModel> GetFreshDistributionAsync(AssetsPageCardsRefreshContext context)
    {
        var key = (context.UserId, context.CurrencyId, context.EndDateTime);
        Task<DistributionCardModel> request;
        lock (_distributionRequests)
        {
            if (!_distributionRequests.TryGetValue(key, out request!))
            {
                request = FetchDistributionAsync(context);
                _distributionRequests.Add(key, request);
            }
        }
        try
        {
            return await request;
        }
        finally
        {
            lock (_distributionRequests)
            {
                if (_distributionRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                    _distributionRequests.Remove(key);
            }
        }
    }

    private readonly Dictionary<(int UserId, int CurrencyId, DateTime Start, DateTime End), Task<PortfolioReturnAttributionResult>> _attributionRequests = [];

    // Share only overlapping requests; never reuse a completed visit.
    public async Task<PortfolioReturnAttributionResult> GetFreshAttributionAsync(AssetsPageCardsRefreshContext context)
    {
        var key = (context.UserId, context.CurrencyId, context.StartDateTime.Date, context.EndDateTime);
        Task<PortfolioReturnAttributionResult> request;
        lock (_attributionRequests)
        {
            if (!_attributionRequests.TryGetValue(key, out request!))
            {
                request = assetsHttpClient.GetReturnAttribution(context.UserId,
                    new Currency { Id = context.CurrencyId }, context.StartDateTime.Date, context.EndDateTime);
                _attributionRequests.Add(key, request);
            }
        }
        try
        {
            return await request;
        }
        finally
        {
            lock (_attributionRequests)
            {
                if (_attributionRequests.TryGetValue(key, out var current) && ReferenceEquals(current, request))
                    _attributionRequests.Remove(key);
            }
        }
    }

    private async Task<DistributionCardModel> FetchDistributionAsync(AssetsPageCardsRefreshContext context)
    {
        var currency = new Currency { Id = context.CurrencyId };
        var types = assetsHttpClient.GetEndAssetsPerType(context.UserId, currency, context.EndDateTime);
        var accounts = assetsHttpClient.GetEndAssetsPerPosition(context.UserId, currency, context.EndDateTime);
        await Task.WhenAll(types, accounts);
        return new DistributionCardModel(await types, await accounts);
    }
}