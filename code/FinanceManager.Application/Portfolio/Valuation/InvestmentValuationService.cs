using FinanceManager.Application.MoneyFlow;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging;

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
    IInvestmentCapitalSeriesService capitalSeries,
    IPriceQuoteRepository quotes,
    MoneyFlowRateCache rateCache,
    ILogger<InvestmentValuationService> logger) : IInvestmentValuationService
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
        var prices = await priceProvider.GetPricesPerUnitAsync(
            open.Select(h => h.AssetListingId).ToList(), targetCurrency, asOf, !requireTargetCurrency, ct);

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
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput>? capitalInputs, CancellationToken ct, bool strict = false)
    {
        if (missing.Count == 0) return (new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>(), new Dictionary<long, DateTimeOffset>());
        // A quote can exist even though its FX rate has not been published. Only pre-quote days use capital.
        var firstQuotes = await quotes.GetFirstQuoteTimes(missing, ct);
        missing.RemoveWhere(id => HasQuote(firstQuotes, id, start));
        var costs = capitalInputs is null
            ? await capitalSeries.GetListingCapitalSeriesAsync(userId, currency, start, end, missing, ct)
            : await capitalSeries.GetListingCapitalSeriesAsync(capitalInputs, currency, start, end, missing, ct, strict);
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
        => (await GetSeriesAsync(userId, targetCurrency, start, end, useBalanceRates: false, null, listingIds: null, ct, omitIncompleteDays: true)).ToDictionary(p => p.Key, p => p.Value.Value);

    public async Task<IReadOnlyDictionary<DateTime, decimal>> GetUserValueSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct) =>
        (await GetSeriesAsync(userId, targetCurrency, start, end, useBalanceRates: false, null, listingIds, ct, omitIncompleteDays: true)).ToDictionary(p => p.Key, p => p.Value.Value);

    public Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetUserValuationSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default) =>
        GetSeriesAsync(userId, targetCurrency, start, end, useBalanceRates: false, null, listingIds: null, ct);

    public Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetUserBalanceSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken ct = default) =>
        GetSeriesAsync(userId, targetCurrency, start, end, useBalanceRates: true, skippedCurrencies, listingIds: null, ct);

    private async Task<IReadOnlyDictionary<DateTime, TimeSeriesModel>> GetSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, bool useBalanceRates, ISet<string>? skippedCurrencies,
        IReadOnlySet<long>? listingIds, CancellationToken ct, bool omitIncompleteDays = false)
    {
        if (start == default || end == default || end < start) return new Dictionary<DateTime, TimeSeriesModel>();

        var startDate = start.Date;
        var endDate = end.Date;
        var inputs = await transactionRepository.GetValuationInputsByUser(
            userId, DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate), ct);
        if (listingIds is not null) inputs = inputs.For(listingIds);
        var listings = HeldListings(inputs);
        if (listings.Count == 0) return new Dictionary<DateTime, TimeSeriesModel>();

        var days = (endDate - startDate).Days + 1;
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>> nativeQuotes = new Dictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>>();
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> prices = new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>();
        HashSet<long> missing;
        if (useBalanceRates)
        {
            // Balances report skipped currencies and share rates with cash and bonds.
            nativeQuotes = await priceProvider.GetNativePriceSeriesAsync(listings, start, end, ct);
            missing = WithoutFullQuotes(nativeQuotes, days);
        }
        else
        {
            prices = await priceProvider.GetPricePerUnitSeriesAsync(listings, targetCurrency, start, end, ct);
            missing = prices.Where(p => p.Value.Count < days || p.Value.Values.Any(v => v <= 0m))
                .Select(p => p.Key).ToHashSet();
        }

        var (costs, firstQuotes) = await GetFallbackCostsAsync(userId, targetCurrency, start, end, missing, capitalInputs: null, ct);
        Dictionary<DateTime, TimeSeriesModel> result = [];
        List<MoneyFlowAmount> amounts = [];
        Dictionary<string, Currency> currencies = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (date, held) in EachDay(inputs, listings, startDate, endDate))
        {
            ct.ThrowIfCancellationRequested();
            decimal dayValue = 0m;
            var isPriced = true;
            var complete = true;
            foreach (var (id, units) in held)
            {
                if (useBalanceRates && nativeQuotes[id].GetValueOrDefault(date) is { Price: > 0m } quote)
                {
                    if (!currencies.TryGetValue(quote.Currency, out var source))
                        currencies[quote.Currency] = source = new Currency(0, quote.Currency, quote.Currency);
                    amounts.Add(new MoneyFlowAmount(date, units * quote.Price, source));
                    continue;
                }

                // Cost before the first quote is already in the target currency.
                var price = useBalanceRates ? 0m : prices[id].GetValueOrDefault(date);
                if (price > 0m || !HasQuote(firstQuotes, id, date))
                {
                    isPriced &= price > 0m;
                    dayValue += Value(units, price, costs, id, date) ?? 0m;
                }
                else if (!useBalanceRates)
                {
                    // A previously quoted holding without a conversion makes the day incomplete: plain values omit it, because
                    // they cannot say so, and models mark it.
                    complete = false;
                    isPriced = false;
                }
            }

            if (!complete && omitIncompleteDays) continue;
            if (dayValue != 0m || !isPriced || date == endDate)
                result[date] = new TimeSeriesModel(date, dayValue) { IsPriced = isPriced };
        }

        if (amounts.Count > 0)
        {
            var fxStart = startDate == endDate ? new RateCalculationPeriod(start, end).FxStart : start;
            var converted = await MoneyFlowConversion.SumByDayAsync(amounts, targetCurrency, fxStart, end, rateCache, logger, skippedCurrencies, ct);
            foreach (var (date, value) in converted)
            {
                if (result.TryGetValue(date, out var point)) point.Value += value;
                else result[date] = new TimeSeriesModel(date, value);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<InvestmentDayValue>> GetDailyValuesAsync(
        int userId, Currency costCurrency, DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct = default)
    {
        if (listingIds.Count == 0 || start == default || end == default || end < start) return [];

        var (startDate, endDate) = (start.Date, end.Date);
        var inputs = (await transactionRepository.GetValuationInputsByUser(
            userId, DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate), ct)).For(listingIds);
        var listings = HeldListings(inputs);
        if (listings.Count == 0) return [];

        var prices = await priceProvider.GetNativePriceSeriesAsync(listings, start, end, ct);
        var missing = WithoutFullQuotes(prices, (endDate - startDate).Days + 1);
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs = missing.Count == 0
            ? []
            : await transactionRepository.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(endDate), ct);
        var (costs, firstQuotes) = await GetFallbackCostsAsync(userId, costCurrency, start, end, missing, capitalInputs, ct, strict: true);

        List<InvestmentDayValue> values = [];
        foreach (var (date, held) in EachDay(inputs, listings, startDate, endDate))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var (id, units) in held)
                values.Add(prices[id].GetValueOrDefault(date) is { Price: > 0m } quote
                    ? new(date, id, units * quote.Price, quote.Currency, IsCost: false)
                    : new(date, id, HasQuote(firstQuotes, id, date) ? null : Value(units, 0m, costs, id, date), costCurrency.ShortName, IsCost: true));
        }
        return values;
    }

    private static List<long> HeldListings(IInvestmentTransactionRepository.UserValuationInputs inputs) =>
        [.. inputs.OpeningPositions.Where(p => p.Quantity != 0m).Select(p => p.AssetListingId)
            .Union(inputs.InWindowTrades.Select(t => t.AssetListingId))];

    private static HashSet<long> WithoutFullQuotes(IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>> quotes, int days) =>
        quotes.Where(p => p.Value.Count < days || p.Value.Values.Any(q => q.Price <= 0m)).Select(p => p.Key).ToHashSet();

    /// <summary>The open positions at the end of every day of the range, in the order of <paramref name="listings"/>.</summary>
    private static IEnumerable<(DateTime Date, List<(long Id, decimal Units)> Held)> EachDay(
        IInvestmentTransactionRepository.UserValuationInputs inputs, List<long> listings, DateTime startDate, DateTime endDate)
    {
        var holdings = inputs.OpeningPositions.Where(p => p.Quantity != 0m).ToDictionary(p => p.AssetListingId, p => p.Quantity);
        var dailyDeltas = inputs.InWindowTrades.GroupBy(t => (t.AssetListingId, Date: t.TradeDate.ToDateTime(TimeOnly.MinValue)))
            .ToDictionary(g => g.Key, g => g.Sum(t => t.SignedQuantity));
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            List<(long Id, decimal Units)> held = [];
            foreach (var id in listings)
            {
                var units = holdings.GetValueOrDefault(id) + dailyDeltas.GetValueOrDefault((id, date));
                holdings[id] = units;
                if (units != 0m) held.Add((id, units));
            }
            yield return (date, held);
        }
    }
}