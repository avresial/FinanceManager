using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.Dashboard;
using FinanceManager.Application.Shared;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.MoneyFlow.Balances;

/// <remarks>Values each remaining purchase lot per owner and bond definition.</remarks>
internal class BondBalanceService(
    IBondTransactionReader bondTransactionReader,
    BondDashboardContext bondDashboardContext,
    ICurrencyExchangeService currencyExchangeService,
    MoneyFlowRateCache rateCache,
    ILogger<BondBalanceService> logger) : IBalanceServiceTyped
{
    public Task<List<TimeSeriesModel>> GetInflow(int userId, Currency currency, DateTime start, DateTime end) =>
        AggregateByDay(userId, currency, start, end, change => change > 0);

    public Task<List<TimeSeriesModel>> GetOutflow(int userId, Currency currency, DateTime start, DateTime end) =>
        AggregateByDay(userId, currency, start, end, change => change < 0);

    public Task<List<TimeSeriesModel>> GetNetCashFlow(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default) =>
        AggregateByDay(userId, currency, start, end, _ => true, skippedCurrencies, cancellationToken);

    public async Task<List<TimeSeriesModel>> GetCapital(int userId, Currency currency, DateTime start, DateTime end) =>
        TimeBucketService.Get((await GetDailyCapital(userId, currency, start, end)).Select(x => (x.Key, x.Value)))
            .Select(bucket => new TimeSeriesModel(bucket.Date, bucket.Objects.Last()))
            .ToList();

    /// <summary>
    /// The capital at the end of every day of the range, before the time bucketing of <see cref="GetCapital"/>, of the given bond
    /// definitions or of all of them.
    /// </summary>
    internal async Task<IReadOnlyDictionary<DateTime, decimal>> GetDailyCapital(int userId, Currency currency, DateTime start, DateTime end,
        IReadOnlySet<int>? bondDetailsIds = null)
    {
        if (end > DateTime.UtcNow) end = DateTime.UtcNow;
        if (start == default || end == default || end.Date < start.Date) return new Dictionary<DateTime, decimal>();
        return await GetOwnerCapital(userId, currency, start, end, bondDetailsIds);
    }

    // Capital is what the user put in: the units already held before the range count on its first day, then each entry's unit movement.
    // Interest changes the pooled value through bond pricing and never changes contributed capital.
    private async Task<Dictionary<DateTime, decimal>> GetOwnerCapital(int userId, Currency currency, DateTime start, DateTime end,
        IReadOnlySet<int>? bondDetailsIds)
    {
        var range = await bondTransactionReader.GetValueRange(userId, start, end);
        if (bondDetailsIds is not null) range = range.For(bondDetailsIds);
        // A bond bought and fully sold before the range has a zero-unit opening: it neither needs its definition nor contributes capital.
        var opening = range.Opening.Where(p => p.Value != 0m).ToList();
        var bondDetails = await bondDashboardContext.LoadReferencedDetailsAsync(
            opening.Select(p => p.PartitionId).Concat(range.Points.Select(p => p.PartitionId)));

        BondDetails GetDetails(int bondDetailsId) => bondDetails.TryGetValue(bondDetailsId, out var details)
            ? details
            : throw new InvalidOperationException($"Bond capital requires details for bond id {bondDetailsId}.");

        List<BondCapitalFlow> flows =
        [
            .. opening.Select(p => new BondCapitalFlow(start.Date, p.Value * GetDetails(p.PartitionId).UnitValue, GetDetails(p.PartitionId).Currency)),
            .. range.Points.Select(p => new BondCapitalFlow(p.PostingDate.Date, p.ValueChange * GetDetails(p.PartitionId).UnitValue, GetDetails(p.PartitionId).Currency)),
        ];

        return await AccumulateCapital(flows, currency, start, end);
    }

    private async Task<Dictionary<DateTime, decimal>> AccumulateCapital(List<BondCapitalFlow> flows, Currency currency, DateTime start, DateTime end)
    {
        if (flows.Count == 0) return [];

        var ratesByCurrency = new Dictionary<string, IReadOnlyDictionary<DateTime, decimal>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in flows.GroupBy(flow => flow.Currency.ShortName, StringComparer.OrdinalIgnoreCase))
        {
            ratesByCurrency[group.Key] = await CurrencyRateSeries.LoadAsync(
                currencyExchangeService,
                group.First().Currency,
                currency,
                start.Date,
                end.Date);
        }

        Dictionary<DateTime, decimal> dailyDeltas = [];
        foreach (var flow in flows)
        {
            if (!ratesByCurrency.TryGetValue(flow.Currency.ShortName, out var rates)
                || !CurrencyRateSeries.TryGet(rates, flow.Date, out var rate))
                continue;

            dailyDeltas[flow.Date] = dailyDeltas.GetValueOrDefault(flow.Date) + flow.Amount * rate;
        }

        Dictionary<DateTime, decimal> cumulative = [];
        decimal capital = 0m;
        for (var date = start.Date; date <= end.Date; date = date.AddDays(1))
        {
            capital += dailyDeltas.GetValueOrDefault(date);
            cumulative[date] = capital;
        }

        return cumulative;
    }

    public async Task<List<TimeSeriesModel>> GetClosingBalance(int userId, Currency currency, DateTime start, DateTime end, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);
        var walk = OwnerLedgerWalk.ForBonds(await bondTransactionReader.GetValueRange(userId, start, end, cancellationToken));
        if (walk.IsEmpty) return [];

        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, walk, cancellationToken);
        var valuation = new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(end));

        List<MoneyFlowAmount> balances = [];
        Dictionary<DateTime, IReadOnlyList<string>> days = [];
        foreach (var (day, positions) in walk.EachDayEnd(start, end))
            days.Add(day, HeldBalanceAmounts.AddBonds(balances, day, positions, bondDashboardContext, valuation));

        // Include explicit zero days so a fully redeemed holding cannot carry into the next bucket.
        var converted = await MoneyFlowConversion.SumByDayAsync(balances, currency, start, end, rateCache, logger, skippedCurrencies, cancellationToken);
        var prices = days.Select(day => (day.Key, (Value: converted.GetValueOrDefault(day.Key), MissingBonds: day.Value)));
        return TimeBucketService.Get(prices).Select(bucket =>
        {
            var closing = bucket.Objects[^1];
            return new TimeSeriesModel(bucket.Date, closing.Value) { IsPriced = closing.MissingBonds.Count == 0, MissingBonds = closing.MissingBonds };
        }).ToList();
    }

    private async Task<List<TimeSeriesModel>> AggregateByDay(int userId, Currency currency, DateTime start, DateTime end,
        Func<decimal, bool> predicate, ISet<string>? skippedCurrencies = null, CancellationToken cancellationToken = default)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);
        return await AggregateOwnerByDay(userId, currency, start, end, predicate, skippedCurrencies, cancellationToken);
    }

    // A purchase costs the unit value and a sale pays out what returns book for it, both in the bond's currency. Like the cash
    // leg, each amount is converted at its posting-date rate, so a purchase funded from cash in the same currency nets to zero.
    private async Task<List<TimeSeriesModel>> AggregateOwnerByDay(int userId, Currency currency, DateTime start, DateTime end,
        Func<decimal, bool> predicate, ISet<string>? skippedCurrencies, CancellationToken cancellationToken)
    {
        if (start.Kind == DateTimeKind.Local) start = start.ToUniversalTime();
        // Sale payouts are priced from the position held when their day opened, so the read starts with the first day.
        var range = await bondTransactionReader.GetValueRange(userId, DateTime.SpecifyKind(start.Date, DateTimeKind.Utc), end, cancellationToken);
        var points = range.Points
            .Where(p => p.PostingDate >= start && p.PostingDate.Date <= end.Date && predicate(p.ValueChange))
            .ToList();
        if (points.Count == 0) return [];

        var bondDetails = await bondDashboardContext.LoadReferencedDetailsAsync(points.Select(p => p.PartitionId), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var payouts = PooledBondSales.GetPayouts(range, bondDetails, new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(end)));

        List<MoneyFlowAmount> flows = [];
        foreach (var point in points)
        {
            if (!bondDetails.TryGetValue(point.PartitionId, out var details))
                throw new InvalidOperationException($"Bond valuation requires details for bond id {point.PartitionId}.");

            // A payout that cannot be determined makes returns unavailable; a series has no such state, so it keeps the principal.
            var amount = point.ValueChange >= 0
                ? point.ValueChange * details.UnitValue
                : -(payouts[point.EntryId] ?? -point.ValueChange * details.UnitValue);
            flows.Add(new MoneyFlowAmount(point.PostingDate.Date, amount, details.Currency));
        }

        var result = await MoneyFlowConversion.SumByDayAsync(flows, currency, start, end, rateCache, logger, skippedCurrencies, cancellationToken);
        if (result.Count == 0) return [];

        return TimeBucketService.Get(result.OrderBy(x => x.Key).Select(x => (x.Key, x.Value)))
                                 .Select(bucket => new TimeSeriesModel(bucket.Date, bucket.Objects.Sum()))
                                 .ToList();
    }

    private sealed record BondCapitalFlow(DateTime Date, decimal Amount, Currency Currency);
}