using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.MoneyFlow;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Portfolio.Valuation;

/// <summary>
/// Replays the owner's Buy/Sell rows (linked to an account or not) into one daily weighted-average cost-basis series, pooling
/// each listing's cost across former accounts and converting each purchase to the target currency at its trade-date rate.
/// </summary>
internal class InvestmentCapitalSeriesService(
    IInvestmentTransactionRepository transactionRepository,
    ICurrencyExchangeService currencyExchangeService) : IInvestmentCapitalSeriesService
{
    public Task<IReadOnlyDictionary<DateTime, decimal>> GetCapitalSeriesAsync(
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default) =>
        BuildUserCapitalSeriesAsync(userId, targetCurrency, start, end, listingIds: null, ct);

    public Task<IReadOnlyDictionary<DateTime, decimal>> GetCapitalSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct) =>
        BuildUserCapitalSeriesAsync(userId, targetCurrency, start, end, listingIds, ct);

    private async Task<IReadOnlyDictionary<DateTime, decimal>> BuildUserCapitalSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, IReadOnlySet<long>? listingIds, CancellationToken ct)
    {
        if (userId == 0 || start == default || end == default || end < start)
            return new Dictionary<DateTime, decimal>();

        var endDate = end.Date;
        var endDateOnly = DateOnly.FromDateTime(endDate);

        var capitalFlowInputs = await transactionRepository.GetCapitalFlowInputsByUser(userId, endDateOnly, ct);
        return await BuildPooledSeriesAsync(
            capitalFlowInputs.Where(input => listingIds is null || listingIds.Contains(input.AssetListingId)), targetCurrency, start.Date, endDate, levels: null, ct);
    }

    public Task<IReadOnlyDictionary<DateTime, decimal>> GetIndexedCapitalSeriesAsync(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, Currency targetCurrency, DateTime start,
        DateTime end, IReadOnlyDictionary<DateTime, decimal> levels, CancellationToken ct) =>
        BuildPooledSeriesAsync(capitalInputs, targetCurrency, start.Date, end.Date, levels, ct);

    private async Task<IReadOnlyDictionary<DateTime, decimal>> BuildPooledSeriesAsync(
        IEnumerable<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, Currency targetCurrency, DateTime startDate,
        DateTime endDate, IReadOnlyDictionary<DateTime, decimal>? levels, CancellationToken ct)
    {
        var capitalFlows = capitalInputs.Select(ToCapitalFlow).ToList();
        if (!capitalFlows.Any(flow => flow.Type == InvestmentTransactionType.Buy))
            return new Dictionary<DateTime, decimal>();

        var ratesByCurrency = await LoadCapitalRatesAsync(
            capitalFlows.Where(flow => flow.Type == InvestmentTransactionType.Buy).ToList(), targetCurrency, endDate, ct);

        return BuildCapitalSeries(capitalFlows, targetCurrency, ratesByCurrency, startDate, endDate, skipUnconvertible: true, levels);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetListingCapitalSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct)
    {
        if (listingIds.Count == 0) return new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>();
        var inputs = await transactionRepository.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(end), ct);
        return await GetListingCapitalSeriesAsync(inputs, targetCurrency, start, end, listingIds, ct);
    }

    public async Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetListingCapitalSeriesAsync(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, Currency targetCurrency, DateTime start,
        DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct, bool strict = false)
    {
        if (listingIds.Count == 0) return new Dictionary<long, IReadOnlyDictionary<DateTime, decimal>>();
        var endDate = DateOnly.FromDateTime(end);
        var flows = capitalInputs.Where(f => listingIds.Contains(f.AssetListingId) && f.TradeDate <= endDate).Select(ToCapitalFlow).ToList();
        var rates = await LoadCapitalRatesAsync(flows.Where(f => f.Type == InvestmentTransactionType.Buy).ToList(),
            targetCurrency, end.Date, ct, strict);
        return flows.GroupBy(f => f.AssetListingId).ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<DateTime, decimal>)BuildCapitalSeries(g, targetCurrency, rates, start.Date, end.Date, skipUnconvertible: false, requireBuyPrices: strict));
    }

    private async Task<Dictionary<string, IReadOnlyDictionary<DateTime, decimal>>> LoadCapitalRatesAsync(
        IReadOnlyCollection<InvestmentCapitalFlow> flows,
        Currency targetCurrency,
        DateTime endDate,
        CancellationToken ct,
        bool strict = false)
    {
        Dictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency =
            new(StringComparer.OrdinalIgnoreCase);

        foreach (var group in flows.GroupBy(flow => flow.Currency, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(group.Key, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase)) continue;
            var source = new Currency(0, group.Key, group.Key);
            var dates = group.Select(flow => flow.Date).Distinct().ToList();
            // Load the history once and carry rates across non-publishing days.
            var rateStart = strict ? new RateCalculationPeriod(dates.Min(), endDate).FxStart : dates.Min();
            var rates = await CurrencyRateSeries.LoadAsync(currencyExchangeService, source, targetCurrency, rateStart, endDate, ct, fillBeforeFirstRate: !strict);
            // When the range has no rate, resolve the purchase dates and the closing date
            // just as point valuation does, once per currency/date, never once per chart day.
            // A buy without its trade-date rate is converted at each day's rate (the as-of fallback).
            foreach (var date in dates.Where(d => !rates.ContainsKey(d)))
            {
                var rate = await GetRate(date);
                if (rate > 0m) rates[date] = rate.Value;
            }
            if (dates.Any(d => !rates.ContainsKey(d)) && !rates.ContainsKey(endDate) && !dates.Contains(endDate))
            {
                var closingRate = await GetRate(endDate);
                if (closingRate > 0m) rates[endDate] = closingRate.Value;
            }
            ratesByCurrency[group.Key] = rates;

            Task<decimal?> GetRate(DateTime date) => ct.CanBeCanceled
                ? currencyExchangeService.GetExchangeRateAsync(source, targetCurrency, date, ct)
                : currencyExchangeService.GetExchangeRateAsync(source, targetCurrency, date);
        }

        return ratesByCurrency;
    }

    // With levels, costs are kept in units of the level on their trade date and each day's total is priced at that day's level.
    // A day without a level is left out.
    private static Dictionary<DateTime, decimal> BuildCapitalSeries(
        IEnumerable<InvestmentCapitalFlow> flows,
        Currency targetCurrency,
        IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> ratesByCurrency,
        DateTime startDate,
        DateTime endDate,
        bool skipUnconvertible,
        IReadOnlyDictionary<DateTime, decimal>? levels = null, bool requireBuyPrices = false)
    {
        Dictionary<long, InvestmentPositionCost> positions = [];
        using var trades = flows.OrderBy(flow => flow.Date).ThenBy(flow => flow.TransactionId).GetEnumerator();
        var hasTrade = trades.MoveNext();
        Dictionary<DateTime, decimal> result = [];
        for (var day = startDate; day <= endDate; day = day.AddDays(1))
        {
            while (hasTrade && trades.Current.Date <= day)
            {
                var flow = trades.Current;
                if (flow.Type == InvestmentTransactionType.Buy && flow.Quantity > 0m)
                {
                    if (!positions.TryGetValue(flow.AssetListingId, out var position))
                        positions[flow.AssetListingId] = position = new();
                    if (requireBuyPrices && flow.UnitPrice <= 0) position.MissingPrice = true;
                    position.Quantity += flow.Quantity;
                    var cost = (flow.Quantity * flow.UnitPrice + (flow.Fee ?? 0m)) * flow.PriceMultiplier;
                    if (levels is not null) cost /= levels[flow.Date];
                    if (string.Equals(flow.Currency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
                        position.CostBasis += cost;
                    else if (ratesByCurrency[flow.Currency].TryGetValue(flow.Date, out var rate))
                        position.CostBasis += cost * rate;
                    else
                        position.AddUnconverted(flow.Currency, cost);
                }
                else if (flow.Type == InvestmentTransactionType.Sell && flow.Quantity > 0m &&
                         positions.TryGetValue(flow.AssetListingId, out var position))
                {
                    if (flow.Quantity >= position.Quantity)
                        positions.Remove(flow.AssetListingId);
                    else
                        position.Sell(flow.Quantity);
                }
                hasTrade = trades.MoveNext();
            }

            // A listing's own series has no cost on a day it cannot convert. The portfolio-wide series keeps
            // the day and counts only the converted cost of that position, so one bad rate cannot blank it.
            decimal? total = 0m;
            foreach (var position in positions.Values)
                total += position.CostAsOf(day, ratesByCurrency) ?? (skipUnconvertible ? position.CostBasis : null);
            if (total is not decimal dayCost) continue;
            if (levels is null || dayCost == 0m) result[day] = dayCost;
            else if (levels.TryGetValue(day, out var level)) result[day] = dayCost * level;
        }

        return result;
    }

    internal static decimal? RemainingCost(IEnumerable<IInvestmentTransactionRepository.UserCapitalFlowInput> inputs,
        Currency currency, DateTime day, IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> rates)
    {
        var series = BuildCapitalSeries(inputs.Select(ToCapitalFlow), currency, rates, day, day, skipUnconvertible: false, requireBuyPrices: true);
        return series.TryGetValue(day, out var cost) && cost > 0m ? cost : null;
    }

    private static InvestmentCapitalFlow ToCapitalFlow(IInvestmentTransactionRepository.UserCapitalFlowInput flow)
    {
        var currency = flow.Currency.Trim();
        var isMinorQuote = DefaultCurrency.MinorQuoteUnits.TryGetValue(currency, out var majorCurrency);
        var multiplier = isMinorQuote ? 0.01m : 1m;

        return new InvestmentCapitalFlow(
            flow.TransactionId,
            flow.AssetListingId,
            flow.TradeDate.ToDateTime(TimeOnly.MinValue).Date,
            flow.Type,
            flow.Quantity,
            flow.UnitPrice,
            flow.Fee,
            isMinorQuote ? majorCurrency! : currency,
            multiplier);
    }

    private sealed record InvestmentCapitalFlow(
        long TransactionId,
        long AssetListingId,
        DateTime Date,
        InvestmentTransactionType Type,
        decimal Quantity,
        decimal UnitPrice,
        decimal? Fee,
        string Currency,
        decimal PriceMultiplier);

    private sealed class InvestmentPositionCost
    {
        public decimal Quantity { get; set; }
        public decimal CostBasis { get; set; }
        public bool MissingPrice { get; set; }
        private readonly Dictionary<string, decimal> _unconverted = new(StringComparer.OrdinalIgnoreCase);

        public void AddUnconverted(string currency, decimal cost) =>
            _unconverted[currency] = _unconverted.GetValueOrDefault(currency) + cost;

        public void Sell(decimal quantity)
        {
            CostBasis -= CostBasis * quantity / Quantity;
            foreach (var (currency, cost) in _unconverted)
                _unconverted[currency] -= cost * quantity / Quantity;
            Quantity -= quantity;
        }

        public decimal? CostAsOf(DateTime day, IReadOnlyDictionary<string, IReadOnlyDictionary<DateTime, decimal>> rates)
        {
            if (MissingPrice) return null;
            var cost = CostBasis;
            foreach (var (currency, amount) in _unconverted)
            {
                if (amount == 0m) continue;
                if (!rates[currency].TryGetValue(day, out var rate)) return null;
                cost += amount * rate;
            }
            return cost;
        }
    }
}