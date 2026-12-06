using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Portfolio.Valuation;

/// <summary>
/// Values the owner's pooled investment holdings: holdings are computed on read from every
/// <see cref="Domain.Transactions.Investments.Entities.InvestmentTransaction"/> owned by the user
/// and each listing is priced through <see cref="IInvestmentPriceProvider"/>. Queries run strictly sequentially because the scoped
/// <c>AppDbContext</c> cannot service concurrent operations.
/// </summary>
internal class InvestmentValuationService(
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentPriceProvider priceProvider,
    IInvestmentCapitalSeriesService capitalSeries, IPriceQuoteRepository quotes) : IInvestmentValuationService
{
    public async Task<IReadOnlyDictionary<long, decimal>> GetUserValueByListingAsync(
        int userId,
        Currency targetCurrency,
        DateTime asOf,
        CancellationToken ct = default) =>
        (await GetUserHoldingValuesAsync(userId, targetCurrency, asOf, ct))
        .ToDictionary(x => x.Holding.AssetListingId, x => x.Value);

    public async Task<IReadOnlyList<InvestmentHoldingValue>> GetUserHoldingValuesAsync(
        int userId,
        Currency targetCurrency,
        DateTime asOf,
        CancellationToken ct = default)
    {
        var holdings = await transactionRepository.GetHoldingsByUserAsOf(userId, DateOnly.FromDateTime(asOf), ct);
        var values = await GetHoldingValuesAsync(userId, holdings, targetCurrency, asOf, ct);
        return values.Where(row => row.HasValue).ToList();
    }

    public Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesAsync(
        int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf, CancellationToken ct = default) =>
        ValueHoldingsAsync(userId, holdings, targetCurrency, asOf, requireTargetCurrency: false, capitalInputs: null, ct);

    public Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesInTargetCurrencyAsync(
        int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf, CancellationToken ct = default) =>
        ValueHoldingsAsync(userId, holdings, targetCurrency, asOf, requireTargetCurrency: true, capitalInputs: null, ct);

    public Task<IReadOnlyList<InvestmentHoldingValue>> GetHoldingValuesInTargetCurrencyAsync(
        int userId, IReadOnlyList<InvestmentHolding> holdings, Currency targetCurrency, DateTime asOf,
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, CancellationToken ct = default) =>
        ValueHoldingsAsync(userId, holdings, targetCurrency, asOf, requireTargetCurrency: true, capitalInputs, ct);

    private async Task<IReadOnlyList<InvestmentHoldingValue>> ValueHoldingsAsync(
        int userId,
        IReadOnlyList<InvestmentHolding> holdings,
        Currency targetCurrency,
        DateTime asOf,
        bool requireTargetCurrency,
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput>? capitalInputs,
        CancellationToken ct)
    {
        var open = holdings.Where(h => h.Units != 0m).ToList();
        Dictionary<long, decimal> prices = [];
        foreach (var holding in open)
        {
            var id = holding.AssetListingId;
            prices[id] = requireTargetCurrency
                ? await priceProvider.GetPriceInTargetCurrencyAsync(id, targetCurrency, asOf, ct)
                : await priceProvider.GetPricePerUnitAsync(id, targetCurrency, asOf, ct);
        }

        var missing = prices.Where(p => p.Value <= 0m).Select(p => p.Key).ToHashSet();
        var (costs, firstQuotes) = await GetFallbackCostsAsync(userId, targetCurrency, asOf, asOf, missing, capitalInputs, ct);
        return open.Select(h =>
        {
            var price = prices[h.AssetListingId];
            var amount = Value(h.Units, price, costs, h.AssetListingId, asOf.Date);
            return new InvestmentHoldingValue(h, amount ?? 0m, price > 0m || HasQuote(firstQuotes, h.AssetListingId, asOf), amount.HasValue);
        }).ToList();
    }

    private async Task<(IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> Costs, IReadOnlyDictionary<long, DateTimeOffset> FirstQuotes)> GetFallbackCostsAsync(
        int userId, Currency currency, DateTime start, DateTime end, HashSet<long> missing,
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput>? capitalInputs, CancellationToken ct)
    {
        if (missing.Count == 0) return (new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>(), new Dictionary<long, DateTimeOffset>());
        // A quote can exist even though its FX rate has not been published. Only pre-quote days use capital.
        var firstQuotes = await quotes.GetFirstQuoteTimes(missing, ct);
        missing.RemoveWhere(id => HasQuote(firstQuotes, id, start));
        var costs = capitalInputs is null
            ? await capitalSeries.GetListingCapitalSeriesAsync(userId, currency, start, end, missing, ct)
            : await capitalSeries.GetListingCapitalSeriesAsync(capitalInputs, currency, start, end, missing, ct);
        return (costs, firstQuotes);
    }

    private static bool HasQuote(IReadOnlyDictionary<long, DateTimeOffset> firstQuotes, long id, DateTime day) =>
        firstQuotes.TryGetValue(id, out var first) && first.UtcDateTime.Date <= MarketCalendar.LastMarketDay(day);

    private static decimal? Value(decimal units, decimal price,
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> costs, long listingId, DateTime date) =>
        price > 0m ? units * price
            : costs.TryGetValue(listingId, out var history) && history.TryGetValue(date, out var basis) ? basis : null;

    public async Task<IReadOnlyDictionary<DateTime, decimal>> GetUserValueSeriesAsync(
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default)
        => (await GetUserValuationSeriesAsync(userId, targetCurrency, start, end, ct)).ToDictionary(p => p.Key, p => p.Value.Value);

    public async Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetUserValuationSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default)
    {
        if (start == default || end == default || end < start) return new Dictionary<DateTime, TimeSeriesModel>();

        var startDate = start.Date;
        var endDate = end.Date;
        var inputs = await transactionRepository.GetValuationInputsByUser(
            userId, DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate), ct);

        var opening = inputs.OpeningPositions.ToDictionary(p => p.AssetListingId, p => p.Quantity);
        var tradesByListing = inputs.InWindowTrades
            .GroupBy(t => t.AssetListingId)
            .ToDictionary(g => g.Key, g => g.Select(t => (t.TradeDate, t.SignedQuantity)).ToList());

        // Exclude positions fully closed before the window so they never trigger unneeded price-series fetches.
        var listingIds = opening.Keys.Union(tradesByListing.Keys)
            .Where(id => opening.GetValueOrDefault(id) != 0m || tradesByListing.ContainsKey(id))
            .ToList();
        if (listingIds.Count == 0) return new Dictionary<DateTime, TimeSeriesModel>();

        var priceSeries = new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>();
        foreach (var listingId in listingIds)
            priceSeries[listingId] = await priceProvider.GetPricePerUnitSeriesAsync(listingId, targetCurrency, start, end, ct);

        var days = (endDate - startDate).Days + 1;
        var missing = priceSeries.Where(p => p.Value.Count < days || p.Value.Values.Any(v => v <= 0m)).Select(p => p.Key).ToHashSet();
        var (costs, firstQuotes) = await GetFallbackCostsAsync(userId, targetCurrency, start, end, missing, capitalInputs: null, ct);
        return BuildSeries(listingIds, opening, tradesByListing, startDate, endDate, priceSeries, costs, firstQuotes);
    }

    // Carry each listing's holding forward across days without a trade and value it at that day's price.
    private static Dictionary<DateTime, TimeSeriesModel> BuildSeries(
        IReadOnlyList<long> listings,
        IReadOnlyDictionary<long, decimal> openingByListing,
        IReadOnlyDictionary<long, List<(DateOnly TradeDate, decimal SignedQuantity)>> tradesByListing,
        DateTime startDate,
        DateTime endDate,
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> priceSeries,
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> costs,
        IReadOnlyDictionary<long, DateTimeOffset> firstQuotes)
    {
        var result = new Dictionary<DateTime, TimeSeriesModel>();

        var holdings = new Dictionary<long, decimal>();
        var dailyDeltas = new Dictionary<long, Dictionary<DateTime, decimal>>();

        foreach (var listingId in listings)
        {
            holdings[listingId] = openingByListing.GetValueOrDefault(listingId, 0m);
            dailyDeltas[listingId] = tradesByListing.TryGetValue(listingId, out var trades)
                ? trades
                    .GroupBy(t => t.TradeDate.ToDateTime(TimeOnly.MinValue))
                    .ToDictionary(g => g.Key, g => g.Sum(t => t.SignedQuantity))
                : [];
        }

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            decimal dayValue = 0m;
            var isPriced = true;
            foreach (var listingId in listings)
            {
                if (dailyDeltas[listingId].TryGetValue(date, out var delta))
                    holdings[listingId] += delta;

                var holding = holdings[listingId];
                if (holding == 0m) continue;

                var price = priceSeries[listingId].GetValueOrDefault(date);
                if (price > 0m || !HasQuote(firstQuotes, listingId, date))
                {
                    isPriced &= price > 0m;
                    dayValue += Value(holding, price, costs, listingId, date) ?? 0m;
                }
            }

            if (dayValue != 0m || !isPriced || date == endDate)
                result[date] = new TimeSeriesModel(date, dayValue) { IsPriced = isPriced };
        }

        return result;
    }
}