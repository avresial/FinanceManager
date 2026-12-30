using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Shared;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <remarks>Balances combine the owner's signed changes per currency.</remarks>
public class CurrencyBalanceService(
    ICashTransactionReader cashTransactionReader,
    ICurrencyRepository currencyRepository,
    MoneyFlowRateCache rateCache,
    ILogger<CurrencyBalanceService> logger) : IBalanceServiceTyped
{
    private static readonly TimeSpan _oneDay = TimeSpan.FromDays(1);

    public async Task<List<TimeSeriesModel>> GetInflow(int userId, Currency currency, DateTime start, DateTime end)
    {
        var result = await AggregateByDay(userId, currency, start, end, change => change > 0);
        return BucketToSeries(result);
    }

    public async Task<List<TimeSeriesModel>> GetOutflow(int userId, Currency currency, DateTime start, DateTime end)
    {
        var result = await AggregateByDay(userId, currency, start, end, change => change < 0);
        return BucketToSeries(result);
    }

    public Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        GetNetCashFlow(userId, currency, start, end, skippedCurrencies, cancellationToken, null);

    internal async Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end,
        ISet<string>? skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads? cashReads)
    {
        var result = await AggregateByDay(userId, currency, start, end, _ => true, skippedCurrencies, cancellationToken, cashReads);
        return BucketToSeries(result);
    }

    // Capital is meaningful only for investment and bond account histories. Currency account
    // entries remain ordinary money-flow records and must not be counted on an account-value chart.
    public Task<List<TimeSeriesModel>> GetCapital(int userId, Currency currency, DateTime start, DateTime end) =>
        Task.FromResult(new List<TimeSeriesModel>());

    public Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        GetClosingBalance(userId, currency, start, end, skippedCurrencies, cancellationToken, null);

    internal async Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end,
        ISet<string>? skippedCurrencies, CancellationToken cancellationToken, DashboardCashReads? cashReads)
    {
        var result = await AggregateClosingBalanceByDay(userId, currency, start, end, skippedCurrencies, cancellationToken, cashReads);
        return BucketToClosingBalanceSeries(result);
    }

    // Each entry is converted at its posting-date rate, as the bond leg is (see MoneyFlowConversion).
    private async Task<Dictionary<DateTime, decimal>> AggregateByDay(int userId, Currency currency, DateTime start, DateTime end,
        Func<decimal, bool> predicate, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default,
        DashboardCashReads? cashReads = null)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);

        cancellationToken.ThrowIfCancellationRequested();
        var result = InitializeDailyResult(start, end);
        var points = (await (cashReads?.GetValueRange(cashTransactionReader, userId, start, end, cancellationToken)
            ?? cashTransactionReader.GetValueRange(userId, start, end, cancellationToken))).Points
            .Where(point => point.PostingDate.Date >= start.Date && point.PostingDate.Date <= end.Date && predicate(point.ValueChange))
            .ToList();

        var currencies = await HeldBalanceAmounts.ResolveCurrenciesAsync(points.Select(point => point.PartitionId), currencyRepository, logger, cancellationToken);

        List<MoneyFlowAmount> flows = [];
        foreach (var point in points)
        {
            if (currencies.TryGetValue(point.PartitionId, out var entryCurrency))
                flows.Add(new MoneyFlowAmount(point.PostingDate.Date, point.ValueChange, entryCurrency));
        }

        foreach (var (day, value) in await MoneyFlowConversion.SumByDayAsync(flows, currency, start, end, rateCache, logger, skippedCurrencies, cancellationToken))
            result[day] += value;

        return result;
    }

    private async Task<Dictionary<DateTime, decimal>> AggregateClosingBalanceByDay(
        int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies, CancellationToken cancellationToken,
        DashboardCashReads? cashReads)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);
        var result = InitializeDailyResult(start, end);
        var walk = new OwnerLedgerWalk(await (cashReads?.GetValueRange(cashTransactionReader, userId, start, end, cancellationToken)
            ?? cashTransactionReader.GetValueRange(userId, start, end, cancellationToken)));
        if (walk.IsEmpty) return result;

        var currencies = await HeldBalanceAmounts.ResolveCurrenciesAsync(walk.PartitionIds, currencyRepository, logger);
        List<MoneyFlowAmount> balances = [];
        foreach (var (day, positions) in walk.EachDayEnd(start, end))
            HeldBalanceAmounts.AddCash(balances, day, positions, currencies);

        foreach (var (day, value) in await MoneyFlowConversion.SumByDayAsync(balances, currency, start, end, rateCache, logger, skippedCurrencies, cancellationToken))
            result[day] = value;

        return result;
    }

    private static Dictionary<DateTime, decimal> InitializeDailyResult(DateTime start, DateTime end)
    {
        Dictionary<DateTime, decimal> result = [];

        for (var date = start.Date; date <= end.Date; date = date.Add(_oneDay))
            result[date] = 0;

        return result;
    }

    private static List<TimeSeriesModel> BucketToSeries(Dictionary<DateTime, decimal> data) =>
        TimeBucketService.Get(data.Select(x => (x.Key, x.Value)))
                         .Select(bucket => new TimeSeriesModel(bucket.Date, bucket.Objects.Sum()))
                         .ToList();

    private static List<TimeSeriesModel> BucketToClosingBalanceSeries(Dictionary<DateTime, decimal> data) =>
        TimeBucketService.Get(data.OrderBy(x => x.Key).Select(x => (x.Key, x.Value)))
                         .Select(bucket => new TimeSeriesModel(bucket.Date, bucket.Objects.Last()))
                         .ToList();
}