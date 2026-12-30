using FinanceManager.Application.Dashboard;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.NetWorth;

/// <summary>
/// Net worth of the owner's pooled transactions: cash and bonds converted at each valuation date and
/// investments per listing, whether or not an entry is linked to an account.
/// </summary>
public class NetWorthService(
    ICashTransactionReader cashTransactionReader,
    IBondTransactionReader bondTransactionReader,
    BondDashboardContext bondDashboardContext,
    IInvestmentValuationService investmentValuationService,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache,
    ILogger<NetWorthService> logger) : INetWorthService
{
    public async Task<decimal?> GetNetWorth(int userId, Currency currency, DateTime date) =>
        (await GetNetWorthPoint(userId, currency, date)).Value;

    public async Task<TimeSeriesModel> GetNetWorthPoint(int userId, Currency currency, DateTime date)
    {
        date = DashboardReadCutoff.Clamp(date, DateTime.UtcNow);

        var cash = await cashTransactionReader.GetPositions(userId, date);
        var currencies = await HeldBalanceAmounts.ResolveCurrenciesAsync(
            cash.Where(p => p.Value != 0m).Select(p => p.PartitionId), currencyRepository, logger);

        // Only the definitions the held bonds actually reference are loaded (detached, no-tracking),
        // and prices memoize in the request-scoped context so the dashboard's other bond paths reuse them.
        var bondPositions = await bondTransactionReader.GetPositions(userId, date);
        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, bondPositions);
        var priceDate = DateOnly.FromDateTime(date);
        var bondValuation = new PooledBondValuation(bondDashboardContext, priceDate);
        List<MoneyFlowAmount> amounts = [];
        HeldBalanceAmounts.AddCash(amounts, date, cash, currencies);
        var missingBonds = HeldBalanceAmounts.AddBonds(amounts, date, bondPositions, bondDashboardContext, bondValuation);
        var converted = await MoneyFlowConversion.SumByDayAsync(amounts, currency, new RateCalculationPeriod(date, date).FxStart, date, rateCache, logger);

        var investments = await investmentValuationService.GetUserBalanceSeriesAsync(userId, currency, date.Date, date.Date);

        return BuildPoint(date.Date, converted.GetValueOrDefault(date.Date), investments.GetValueOrDefault(date.Date), missingBonds);
    }

    public async Task<Dictionary<DateTime, decimal>> GetNetWorth(int userId, Currency currency, DateTime start, DateTime end) =>
        (await GetNetWorthSeries(userId, currency, start, end)).ToDictionary(p => p.DateTime, p => p.Value);

    public Task<List<TimeSeriesModel>> GetNetWorthSeries(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        GetNetWorthSeries(userId, currency, start, end, skippedCurrencies, cancellationToken, null);

    internal async Task<List<TimeSeriesModel>> GetNetWorthSeries(int userId, Currency currency, DateTime start, DateTime end,
        ISet<string>? skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads? cashReads)
    {
        if (start == new DateTime()) return [];
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);

        var cashWalk = new OwnerLedgerWalk(await (cashReads?.GetValueRange(cashTransactionReader, userId, start, end, cancellationToken)
            ?? cashTransactionReader.GetValueRange(userId, start, end, cancellationToken)));
        var bondWalk = OwnerLedgerWalk.ForBonds(await bondTransactionReader.GetValueRange(userId, start, end, cancellationToken));
        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, bondWalk, cancellationToken);

        // One batched call prices each distinct listing once across all of the owner's trades,
        // rather than a per-day round-trip on the shared AppDbContext (which EF Core cannot service concurrently anyway).
        var investmentValues = await investmentValuationService.GetUserBalanceSeriesAsync(userId, currency, start.Date, end.Date, skippedCurrencies, cancellationToken);

        // Each distinct bond (anchor, units) combination is accrued once through the range end and read per day.
        var bondValuation = new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(end));

        var currencies = await HeldBalanceAmounts.ResolveCurrenciesAsync(cashWalk.PartitionIds, currencyRepository, logger);
        List<MoneyFlowAmount> amounts = [];
        Dictionary<DateTime, IReadOnlyList<string>> days = [];
        // Keep the walk-back instant for the ledger cutoff. Exchange rates and chart keys use calendar days.
        for (var instant = end; instant >= start; instant = instant.AddDays(-1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            HeldBalanceAmounts.AddCash(amounts, instant, cashWalk.At(instant), currencies);
            days.Add(instant.Date, HeldBalanceAmounts.AddBonds(amounts, instant, bondWalk.At(instant), bondDashboardContext, bondValuation));
        }

        var fxStart = start.Date == end.Date ? new RateCalculationPeriod(start, end).FxStart : start;
        var converted = await MoneyFlowConversion.SumByDayAsync(amounts, currency, fxStart, end, rateCache, logger, skippedCurrencies, cancellationToken);
        List<TimeSeriesModel> result = [];
        foreach (var (day, missingBonds) in days)
            result.Add(BuildPoint(day, converted.GetValueOrDefault(day), investmentValues.GetValueOrDefault(day), missingBonds));
        return result;
    }

    private static TimeSeriesModel BuildPoint(DateTime day, decimal converted, TimeSeriesModel? investments, IReadOnlyList<string> missingBonds) =>
        new(day, Math.Round(converted + (investments?.Value ?? 0m), 2))
        {
            IsPriced = missingBonds.Count == 0 && (investments?.IsPriced ?? true),
            MissingBonds = missingBonds,
        };
}