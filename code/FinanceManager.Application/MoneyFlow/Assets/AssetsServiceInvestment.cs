using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.MoneyFlow.Assets;

/// <summary>Values the owner's holdings and computes weighted-average unrealized gain or loss per listing.</summary>
internal class AssetsServiceInvestment(
    IInvestmentValuationService valuationService,
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentCapitalSeriesService capitalSeries,
    IDividendPaymentRepository dividendRepository) : IAssetsServiceTyped, IInvestmentAppreciationService
{
    private const string _investmentsGroupName = "Investments";

    // Legacy parity: any non-zero holding counts, including an oversold (negative) one. A recorded dividend also counts, so the
    // Assets page stays reachable for an owner who sold everything but still has payouts to review.
    public async Task<bool> HasAssets(int userId) =>
        (await transactionRepository.GetHoldingsByUserAsOf(userId, DateOnly.FromDateTime(DateTime.UtcNow))).Count > 0
        || await dividendRepository.HasPayments(userId);

    public async Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end)
    {
        if (end > DateTime.UtcNow) end = DateTime.UtcNow;
        if (start == default) return [];

        var series = await valuationService.GetUserValuationSeriesAsync(userId, currency, start, end);
        if (series.Count == 0) return [];

        // The valuation omits days that value to zero; fill them so a position sold out mid-range drops to zero
        // instead of being carried forward by the bucketing, as cash and bonds already do.
        List<TimeSeriesModel> result = [];
        for (var day = start.Date; day <= end.Date; day = day.AddDays(1))
            result.Add(series.GetValueOrDefault(day) ?? new TimeSeriesModel(day, 0m));
        return result;
    }

    // Investments hold equities/ETFs, classified under the Stock investment type. Other types
    // contribute nothing here so the per-type breakdown does not double count against bonds/cash.
    public async Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end, InvestmentType investmentType)
    {
        if (investmentType != InvestmentType.Stock) return [];
        return await GetAssetsTimeSeries(userId, currency, start, end);
    }

    public async Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken = default)
    {
        var values = await valuationService.GetUserHoldingValuesAsync(userId, currency, asOfDate, cancellationToken);
        if (values.Count == 0) return new([], []);

        return new(GetPerType(values).ToList(), GetPerListing(values).ToList());
    }

    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerPosition(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var row in (await GetEndAssetsDistribution(userId, currency, asOfDate)).PerPosition)
            yield return row;
    }

    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerType(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var row in (await GetEndAssetsDistribution(userId, currency, asOfDate)).PerType)
            yield return row;
    }

    private static IEnumerable<NameValueResult> GetPerType(IReadOnlyList<InvestmentHoldingValue> values)
    {
        var total = values.Sum(x => x.Value);
        if (total > 0 || values.Any(x => !x.IsPriced))
            yield return new NameValueResult(InvestmentType.Stock.ToString(), total) { IsPriced = values.All(x => x.IsPriced) };
    }

    // One row per held (positive) listing, named by ticker. Two shown listings that share a ticker also show their exchange so the rows stay distinguishable.
    private static IEnumerable<NameValueResult> GetPerListing(IReadOnlyList<InvestmentHoldingValue> values)
    {
        var shown = values.Where(x => x.Value > 0).ToList();
        var tickerCounts = shown.GroupBy(x => x.Holding.Ticker).ToDictionary(g => g.Key, g => g.Count());

        foreach (var (holding, value, isPriced, _) in shown)
        {
            var name = tickerCounts[holding.Ticker] > 1 && !string.IsNullOrWhiteSpace(holding.ExchangeName)
                ? $"{holding.Ticker} ({holding.ExchangeName})"
                : holding.Ticker;
            yield return new NameValueResult(name, value) { Kind = InvestmentType.Stock.ToString(), IsPriced = isPriced };
        }
    }

    public Task<List<UnrealizedGainLossInstrumentResult>> GetUnrealizedGainLossPerInstrument(int userId, Currency currency, DateTime asOfDate) =>
        GetOwnerInstrumentsAsync(userId, currency, asOfDate, default);

    private async Task<List<UnrealizedGainLossInstrumentResult>> GetOwnerInstrumentsAsync(int userId, Currency currency, DateTime asOfDate, CancellationToken ct)
    {
        if (userId == 0) return [];

        var holdings = await transactionRepository.GetHoldingsByUserAsOf(userId, DateOnly.FromDateTime(asOfDate), ct);
        var open = holdings.Where(h => h.Units > 0m).ToList();
        var values = await valuationService.GetHoldingValuesAsync(userId, open, currency, asOfDate, ct);
        var costs = await capitalSeries.GetListingCapitalSeriesAsync(userId, currency, asOfDate, asOfDate, Quoted(values), ct);
        return ToInstruments(values, costs, asOfDate);
    }

    /// <summary>
    /// Values <paramref name="open"/> strictly in <paramref name="currency"/> (no USD fallback) from capital-flow inputs the caller read
    /// once, so several currency groups share one read of the capital history.
    /// </summary>
    internal async Task<List<UnrealizedGainLossInstrumentResult>> GetInstrumentsInCurrencyAsync(int userId, IReadOnlyList<InvestmentHolding> open,
        Currency currency, DateTime asOfDate, IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, CancellationToken ct)
    {
        var values = await valuationService.GetHoldingValuesInTargetCurrencyAsync(userId, open, currency, asOfDate, capitalInputs, ct);
        var costs = await capitalSeries.GetListingCapitalSeriesAsync(capitalInputs, currency, asOfDate, asOfDate, Quoted(values), ct);
        return ToInstruments(values, costs, asOfDate);
    }

    private static HashSet<long> Quoted(IReadOnlyList<InvestmentHoldingValue> values) =>
        values.Where(v => v.IsPriced && v.HasValue).Select(v => v.Holding.AssetListingId).ToHashSet();

    private static List<UnrealizedGainLossInstrumentResult> ToInstruments(IReadOnlyList<InvestmentHoldingValue> values,
        IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>> costs, DateTime asOfDate)
    {
        List<UnrealizedGainLossInstrumentResult> results = [];
        foreach (var (holding, value, isPriced, hasValue) in values)
        {
            decimal? cost = null;
            if (!isPriced && hasValue)
                cost = value;
            else if (costs.TryGetValue(holding.AssetListingId, out var series) && series.TryGetValue(asOfDate.Date, out var basis))
                cost = basis;

            var gain = new GainLoss(cost ?? 0m, value);
            var warning = !cost.HasValue ? "No exchange rate available. Excluded from totals."
                : !isPriced ? "No market price. Valued at remaining cost basis." : null;
            results.Add(new(_investmentsGroupName, holding.Ticker, holding.Ticker, holding.Units, cost ?? 0m, value,
                gain.Amount, gain.Percent, asOfDate, !cost.HasValue || !hasValue, warning, isPriced));
        }
        return results;
    }

    public async Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerGroup(int userId, Currency currency, DateTime asOfDate)
    {
        var result = await GetForUserAsync(userId, currency, asOfDate);
        return result is null ? [] : [result];
    }

    public async Task<UnrealizedGainLossResult?> GetForUserAsync(int userId, Currency currency, DateTime asOfDate, CancellationToken ct = default)
    {
        var instrumentResults = await GetOwnerInstrumentsAsync(userId, currency, asOfDate, ct);

        // Pooled holdings belong to the owner, not to an account: one aggregate row without an account id.
        return instrumentResults.Count == 0
            ? null
            : AggregateGroupResult(_investmentsGroupName, instrumentResults, asOfDate);
    }

    private static UnrealizedGainLossResult AggregateGroupResult(
        string accountName,
        IEnumerable<UnrealizedGainLossInstrumentResult> instrumentResults,
        DateTime asOfDate)
    {
        var instruments = instrumentResults.ToList();
        var included = instruments.Where(x => !x.IsExcludedFromTotals).ToList();
        var costBasis = included.Sum(x => x.CostBasis);
        var currentValue = included.Sum(x => x.CurrentValue ?? 0m);
        var gainLoss = new GainLoss(costBasis, currentValue);

        return new UnrealizedGainLossResult(
            accountName,
            costBasis,
            currentValue,
            gainLoss.Amount,
            gainLoss.Percent,
            asOfDate,
            instruments.Count(x => x.IsExcludedFromTotals),
            instruments.Count(x => !x.IsPriced && !x.IsExcludedFromTotals));
    }
}