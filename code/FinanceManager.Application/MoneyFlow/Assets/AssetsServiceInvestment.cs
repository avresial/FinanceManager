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
    ICurrencyExchangeService currencyExchangeService,
    IDividendPaymentRepository dividendRepository) : IAssetsServiceTyped, IInvestmentAppreciationService
{
    private const string _investmentsGroupName = "Investments";

    // Legacy parity: any non-zero holding counts, including an oversold (negative) one. A recorded dividend also counts, so the
    // Assets page stays reachable for an owner who sold everything but still has payouts to review.
    public async Task<bool> IsAnyAccountWithAssets(int userId) =>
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

    public async IAsyncEnumerable<NameValueResult> GetEndAssetsPerAccount(int userId, Currency currency, DateTime asOfDate)
    {
        foreach (var row in (await GetEndAssetsDistribution(userId, currency, asOfDate)).PerAccount)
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

        foreach (var (holding, value, isPriced) in shown)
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

        // A trade posted at any time on the as-of day counts, so read through the following midnight and keep the day filter below.
        var transactions = await transactionRepository.GetByUser(userId, DateOnly.MinValue, asOfDate.Date == DateTime.MaxValue.Date ? DateOnly.MaxValue : DateOnly.FromDateTime(asOfDate).AddDays(1), ct);
        return await GetUnrealizedGainLossInstrumentsAsync(userId, transactions, _investmentsGroupName, currency, asOfDate, ct);
    }

    public async Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerAccount(int userId, Currency currency, DateTime asOfDate)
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
            : AggregateAccountResult(_investmentsGroupName, instrumentResults, asOfDate);
    }

    private async Task<List<UnrealizedGainLossInstrumentResult>> GetUnrealizedGainLossInstrumentsAsync(
        int userId,
        IReadOnlyList<InvestmentTransaction> allTransactions,
        string accountName,
        Currency currency,
        DateTime asOfDate,
        CancellationToken cancellationToken = default)
    {
        var trades = allTransactions.Where(t => t.TradeDate <= DateOnly.FromDateTime(asOfDate)).ToLookup(t => t.AssetListingId);
        var holdings = trades.Select(group =>
        {
            var listing = group.First().AssetListing;
            return new InvestmentHolding(group.Key, listing?.Ticker ?? group.Key.ToString(), listing?.ExchangeName ?? string.Empty,
                listing?.Asset?.Type ?? AssetType.Other, group.Sum(t => t.SignedQuantity));
        }).Where(h => h.Units > 0m).ToList();

        List<UnrealizedGainLossInstrumentResult> results = [];
        var values = await valuationService.GetHoldingValuesAsync(userId, holdings, currency, asOfDate, cancellationToken);
        foreach (var row in values)
        {
            var (position, currentValue, isPriced) = row;
            var holding = position.Units;
            var instrumentName = position.Ticker;
            if (!isPriced && row.HasValue)
            {
                results.Add(new UnrealizedGainLossInstrumentResult(accountName, instrumentName, instrumentName, holding,
                    currentValue, currentValue, 0m, 0m, asOfDate, false, "No market price. Valued at remaining cost basis.")
                { IsPriced = false });
                continue;
            }

            var buys = trades[position.AssetListingId].Where(t => t.Type == InvestmentTransactionType.Buy).ToList();
            var boughtQty = buys.Sum(t => t.Quantity);
            decimal boughtCost = 0m;
            var missingExchangeRate = false;
            foreach (var buy in buys)
            {
                var exchangeRate = await GetBuyExchangeRateAsync(buy, currency, asOfDate, cancellationToken);
                if (exchangeRate is not decimal rate || rate <= 0m)
                {
                    missingExchangeRate = true;
                    break;
                }

                boughtCost += (buy.Quantity * buy.UnitPrice + (buy.Fee ?? 0m)) * rate;
            }

            var avgCost = boughtQty > 0 ? boughtCost / boughtQty : 0m;
            var costBasis = avgCost * holding;
            var excluded = !isPriced || missingExchangeRate;
            string? warning = !isPriced
                ? "No price available for this instrument."
                : missingExchangeRate ? "No exchange rate available for the transaction date." : null;
            var gainLoss = new GainLoss(costBasis, currentValue);

            results.Add(new UnrealizedGainLossInstrumentResult(
                accountName,
                instrumentName,
                instrumentName,
                holding,
                costBasis,
                currentValue,
                gainLoss.Amount,
                gainLoss.Percent,
                asOfDate,
                excluded,
                warning)
            { IsPriced = isPriced });
        }

        return results;
    }

    private static UnrealizedGainLossResult AggregateAccountResult(
        string accountName,
        IEnumerable<UnrealizedGainLossInstrumentResult> instrumentResults,
        DateTime asOfDate)
    {
        var instruments = instrumentResults.ToList();
        var included = instruments.Where(x => !x.IsExcludedFromTotals).ToList();
        var costBasis = included.Sum(x => x.CostBasis);
        var currentValue = included.Sum(x => x.CurrentValue);
        var gainLoss = new GainLoss(costBasis, currentValue);

        return new UnrealizedGainLossResult(
            accountName,
            costBasis,
            currentValue,
            gainLoss.Amount,
            gainLoss.Percent,
            asOfDate,
            instruments.Count(x => x.IsExcludedFromTotals))
        {
            UnpricedInstrumentsCount = instruments.Count(x => !x.IsPriced || x.IsExcludedFromTotals)
        };
    }

    // The capital value of a holding is its remaining buy cost converted into the target currency at
    // the trade-date rate. Historical FX rates are sometimes missing (old trades, thinly-quoted pairs),
    // and dropping the whole holding from the totals in that case is exactly what made an account's
    // capital value — and therefore its gain/loss — collapse to 0 even while the position was still
    // valued fine. Fall back to the as-of-date rate for the same pair so the position keeps a
    // best-effort capital value instead of being excluded.
    private async Task<decimal?> GetBuyExchangeRateAsync(
        InvestmentTransaction buy,
        Currency targetCurrency,
        DateTime asOfDate,
        CancellationToken cancellationToken)
    {
        var purchaseCurrency = buy.Currency;
        if (string.Equals(purchaseCurrency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase))
            return 1m;

        var sourceCurrency = new Currency { ShortName = purchaseCurrency, Symbol = purchaseCurrency };
        var tradeDateRate = cancellationToken.CanBeCanceled
            ? await currencyExchangeService.GetExchangeRateAsync(
                sourceCurrency,
                targetCurrency,
                buy.TradeDate.ToDateTime(TimeOnly.MinValue),
                cancellationToken)
            : await currencyExchangeService.GetExchangeRateAsync(
                sourceCurrency,
                targetCurrency,
                buy.TradeDate.ToDateTime(TimeOnly.MinValue));
        if (tradeDateRate is decimal rate && rate > 0m)
            return rate;

        return cancellationToken.CanBeCanceled
            ? await currencyExchangeService.GetExchangeRateAsync(sourceCurrency, targetCurrency, asOfDate, cancellationToken)
            : await currencyExchangeService.GetExchangeRateAsync(sourceCurrency, targetCurrency, asOfDate);
    }
}