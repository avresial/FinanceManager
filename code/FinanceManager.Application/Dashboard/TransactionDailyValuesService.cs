using FinanceManager.Application.MoneyFlow;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared;
using Microsoft.Extensions.Logging;

namespace FinanceManager.Application.Dashboard;

/// <summary>
/// Daily cash, bond and investment values of the selected types in one currency, for the Transactions chart. Every part is collected in its
/// own currency and converted at that day's rate. Purchase cost, as in Dashboard net worth, is converted at the trade-date rates.
/// </summary>
public sealed class TransactionDailyValuesService(
    ICashTransactionReader cashReader,
    IBondTransactionReader bondReader,
    BondDashboardContext bondContext,
    IInvestmentTransactionRepository trades,
    IAssetListingRepository listings,
    IInvestmentValuationService valuation,
    IInvestmentCapitalSeriesService capitalSeries,
    IInvestmentBenchmarkService benchmarkSeries,
    TransactionHoldingsValueService holdingsValue,
    ICurrencyRepository currencies,
    IUserRepository users,
    MoneyFlowRateCache rateCache,
    ILogger<TransactionDailyValuesService> logger)
{
    public async Task<TransactionDailyValuesDto> GetAsync(int userId, TransactionLogQuery query, CancellationToken ct)
    {
        var start = TransactionLogQuery.AsUtc(query.Start).Date;
        var end = TransactionLogQuery.AsUtc(query.End);
        // Like Dashboard net worth, today counts as a whole day. Nothing later does, whatever its type.
        var today = UtcDay.EndOf(DateTime.UtcNow);
        if (end > today) end = today;
        using var cutoff = DashboardReadCutoff.Enter(today);

        var selected = query.Currencies ?? [];
        if (start > end) return new((await GetTargetAsync(userId, selected, [], ct)).ShortName, [], [], null, []);

        var visible = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsVisible(string? currency) => visible.Count == 0 || (currency is not null && visible.Contains(currency));
        HashSet<TransactionKind> kinds = query.Kinds is { Count: > 0 } requested
            ? [.. requested.Select(kind => kind == TransactionKind.Dividend ? TransactionKind.Investment : kind)]
            : [TransactionKind.Cash, TransactionKind.Bond, TransactionKind.Investment];

        // The readers share a scoped DbContext, so they run one after another.
        var opening = start.AddDays(-1);
        var values = new NativeValues();
        if (kinds.Contains(TransactionKind.Cash)) await AddCashAsync(values, userId, opening, end, IsVisible, ct);
        if (kinds.Contains(TransactionKind.Bond)) await AddBondsAsync(values, userId, opening, end, IsVisible, ct);
        var holdings = kinds.Contains(TransactionKind.Investment) ? await GetHoldingsAsync(userId, opening, end, IsVisible, ct) : [];

        var target = await GetTargetAsync(userId, selected,
            [.. Codes([.. values.Cash, .. values.CashOwed, .. values.Bonds]), .. holdings.Values.Select(holding => holding.Currency).OfType<string>()], ct);
        foreach (var row in await valuation.GetDailyValuesAsync(userId, target, opening, end, holdings.Keys.ToHashSet(), ct))
        {
            var (ticker, currency) = holdings[row.AssetListingId];
            if (row.Value is not decimal value) values.Unvalued.Add((row.Date, TransactionKind.Investment, ticker));
            else values.Investments.Add(new(row.Date, value, new Currency(0, row.Currency, row.Currency)));
            if (row is { IsCost: true, Value: not null } && currency is not null) values.CostCurrencies.Add(currency);
        }

        var single = kinds.Count == 1 ? kinds.Single() : (TransactionKind?)null;
        var lines = single == TransactionKind.Investment ? await GetLinesAsync(userId, target, opening, end, holdings.Keys.ToHashSet(), IsVisible, ct) : null;
        List<MoneyFlowAmount> all = [.. values.Cash, .. values.CashOwed, .. values.Bonds, .. values.Investments];
        // One range for every part, so each currency pair is loaded once. Its first week only supplies the last rate known by the first value.
        var fxStart = new RateCalculationPeriod(all.Count == 0 ? opening : all.Min(amount => amount.Date), end).FxStart;
        var cash = await ConvertAsync(values.Cash);
        var owed = await ConvertAsync(values.CashOwed);
        var bonds = await ConvertAsync(values.Bonds, TransactionKind.Bond);
        var investments = await ConvertAsync(values.Investments, TransactionKind.Investment);
        var capital = lines?.Capital ?? (await ConvertAsync(values.BondPrincipals)).Sums;

        List<TransactionDailyValuePointDto> points = [];
        for (var day = opening; day <= end; day = day.AddDays(1))
        {
            var point = new TransactionDailyValuePointDto(day, cash.On(day), owed.On(day), bonds.On(day), investments.On(day))
            {
                IsPartial = cash.LeftOut.Contains(day) || owed.LeftOut.Contains(day) || bonds.LeftOut.Contains(day) || investments.LeftOut.Contains(day),
            };
            points.Add(single is null or TransactionKind.Cash ? point : point with
            {
                Capital = LineOn(capital, point),
                Benchmark = lines is null ? null : LineOn(lines.Benchmark.Values, point),
            });
        }

        List<MoneyFlowAmount> unconverted = [.. cash.Unconverted, .. owed.Unconverted, .. bonds.Unconverted, .. investments.Unconverted];
        var targetCode = Code(target);
        return new(targetCode, [.. Codes(all.Except(unconverted)).Union(values.CostCurrencies).Where(code => code != targetCode).Order(StringComparer.Ordinal)],
            [.. kinds.Where(values.Holds).Order().Select(kind => (TransactionKindDto)kind)], points[0], points[1..])
        {
            MissingCurrencies = [.. Codes(unconverted)],
            MissingHoldings = [.. values.Unvalued.Select(holding => new TransactionMissingHoldingDto((TransactionKindDto)holding.Kind, holding.Name))
                .Distinct().OrderBy(holding => holding.Kind).ThenBy(holding => holding.Name, StringComparer.Ordinal)],
            BenchmarkName = lines?.BenchmarkName,
            BenchmarkUnavailable = lines?.Benchmark.UnavailableReason,
        };

        async Task<ConvertedPart> ConvertAsync(List<MoneyFlowAmount> amounts, TransactionKind? kind = null)
        {
            List<MoneyFlowAmount> skipped = [];
            var sums = await MoneyFlowConversion.SumByDayAsync(amounts, target, fxStart, end, rateCache, logger,
                cancellationToken: ct, fillBeforeFirstRate: false, skippedFlows: skipped);
            return new(sums, skipped,
                [.. skipped.Select(amount => amount.Date), .. values.Unvalued.Where(holding => holding.Kind == kind).Select(holding => holding.Date)]);
        }

        // A day worth nothing has no cost either. Any other day without a cost has an unknown one.
        static decimal? LineOn(IReadOnlyDictionary<DateTime, decimal> line, TransactionDailyValuePointDto point) =>
            line.TryGetValue(point.Date, out var value) ? Round(value) : point.Total == 0m ? 0m : null;
    }

    private async Task AddCashAsync(NativeValues values, int userId, DateTime start, DateTime end, Func<string?, bool> isVisible, CancellationToken ct)
    {
        var walk = new OwnerLedgerWalk(await cashReader.GetValueRange(userId, start, end, ct));
        var held = (await HeldBalanceAmounts.ResolveCurrenciesAsync(walk.PartitionIds, currencies, logger, ct))
            .Where(currency => isVisible(currency.Value.ShortName)).ToDictionary();
        List<MoneyFlowAmount> balances = [];
        foreach (var (day, positions) in walk.EachDayEnd(start, end))
            HeldBalanceAmounts.AddCash(balances, day, positions, held);
        values.Cash.AddRange(balances.Where(balance => balance.Amount > 0m));
        values.CashOwed.AddRange(balances.Where(balance => balance.Amount < 0m));
    }

    private async Task AddBondsAsync(NativeValues values, int userId, DateTime start, DateTime end, Func<string?, bool> isVisible, CancellationToken ct)
    {
        var range = await bondReader.GetValueRange(userId, start, end, ct);
        var ids = range.Opening.Select(p => p.PartitionId).Concat(range.Points.Select(p => p.PartitionId)).ToHashSet();
        if (ids.Count == 0) return;

        var details = await bondContext.LoadReferencedDetailsAsync(ids, ct);
        ids.RemoveWhere(id => !details.TryGetValue(id, out var bond) || !isVisible(TransactionHoldingsValueService.CurrencyCode(bond.Currency.ShortName)));
        var bondValuation = new PooledBondValuation(bondContext, DateOnly.FromDateTime(end));
        foreach (var (day, positions) in OwnerLedgerWalk.ForBonds(range.For(ids)).EachDayEnd(start, end))
            values.Unvalued.AddRange(HeldBalanceAmounts.AddBonds(values.Bonds, day, positions, bondContext, bondValuation, values.BondPrincipals)
                .Select(name => (day, TransactionKind.Bond, name)));
    }

    private async Task<Dictionary<long, (string Ticker, string? Currency)>> GetHoldingsAsync(
        int userId, DateTime start, DateTime end, Func<string?, bool> isVisible, CancellationToken ct)
    {
        var inputs = await trades.GetValuationInputsByUser(userId, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), ct);
        var ids = inputs.OpeningPositions.Select(p => p.AssetListingId).Union(inputs.InWindowTrades.Select(t => t.AssetListingId)).ToList();
        if (ids.Count == 0) return [];

        return (await listings.GetByIds(ids, ct))
            .Select(listing => (listing.Id, listing.Ticker, Currency: TransactionHoldingsValueService.ListingCurrencyCode(listing.TradingCurrency)))
            .Where(listing => isVisible(listing.Currency)).ToDictionary(listing => listing.Id, listing => (listing.Ticker, listing.Currency));
    }

    private async Task<InvestmentLines> GetLinesAsync(
        int userId, Currency target, DateTime start, DateTime end, IReadOnlySet<long> held, Func<string?, bool> isVisible, CancellationToken ct)
    {
        var capital = await capitalSeries.GetCapitalSeriesAsync(userId, target, start, end, held, ct);
        var (benchmarkId, name) = await holdingsValue.GetBenchmarkAsync(userId, ct);
        // Listings sold before the range count too, so the benchmark starts at the same purchase in every range.
        var traded = (await holdingsValue.GetListingsByCurrencyAsync(userId, start, end, ct)).Where(group => isVisible(group.Key))
            .SelectMany(group => group).Select(listing => listing.Id).ToHashSet();
        var benchmark = await benchmarkSeries.GetBenchmarkSeriesAsync(benchmarkId, userId, target, start, end, traded, ct);
        return new(capital, benchmark, name);
    }

    // Original amounts when there is only one currency, picked or held; otherwise the owner's main currency.
    private async Task<Currency> GetTargetAsync(int userId, IReadOnlyList<string> selected, IReadOnlyList<string> held, CancellationToken ct)
    {
        if ((selected.Count == 1 ? selected : held.Distinct().ToList()) is [var only]) return new Currency(0, only, only);

        return await users.GetUser(userId) is { } user && await currencies.GetCurrency(user.PreferredCurrencyId, ct) is Currency preferred
            ? preferred
            : DefaultCurrency.PLN;
    }

    private static IEnumerable<string> Codes(IEnumerable<MoneyFlowAmount> amounts) =>
        amounts.Select(amount => Code(MoneyFlowConversion.ToMajor(amount.Currency).Major)).Distinct().Order(StringComparer.Ordinal);

    private static string Code(Currency currency) => currency.ShortName.Trim().ToUpperInvariant();

    // The only rounding: the total is the sum of the rounded parts, so it always matches what the page shows.
    private static decimal Round(decimal value) => Math.Round(value, 2);

    private sealed record InvestmentLines(IReadOnlyDictionary<DateTime, decimal> Capital, InvestmentBenchmarkSeries Benchmark, string BenchmarkName);

    /// <summary>One part of the total in the target currency. Days with something that could not be valued or converted are in <paramref name="LeftOut"/>.</summary>
    private sealed record ConvertedPart(Dictionary<DateTime, decimal> Sums, List<MoneyFlowAmount> Unconverted, HashSet<DateTime> LeftOut)
    {
        public decimal? On(DateTime day) => Sums.TryGetValue(day, out var value) ? Round(value) : LeftOut.Contains(day) ? null : 0m;
    }

    /// <summary>Everything held at the end of each day, in its own currency except purchase cost, and the holdings that could not be valued.</summary>
    private sealed class NativeValues
    {
        public List<MoneyFlowAmount> Cash { get; } = [];
        public List<MoneyFlowAmount> CashOwed { get; } = [];
        public List<MoneyFlowAmount> Bonds { get; } = [];
        public List<MoneyFlowAmount> BondPrincipals { get; } = [];
        public List<MoneyFlowAmount> Investments { get; } = [];
        public HashSet<string> CostCurrencies { get; } = [];
        public List<(DateTime Date, TransactionKind Kind, string Name)> Unvalued { get; } = [];

        public bool Holds(TransactionKind kind) => Unvalued.Any(holding => holding.Kind == kind) || kind switch
        {
            TransactionKind.Cash => Cash.Count + CashOwed.Count > 0,
            TransactionKind.Bond => Bonds.Count > 0,
            _ => Investments.Count > 0,
        };
    }
}