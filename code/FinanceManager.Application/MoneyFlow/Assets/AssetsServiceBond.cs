using FinanceManager.Application.Dashboard;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared;

namespace FinanceManager.Application.MoneyFlow.Assets;

/// <summary>
/// Bond assets are the pooled bond units per definition: all of a user's entries of one bond add up whatever account they belong to,
/// and each remaining lot accrues from its purchase date. Unrealized gain/loss follows the same pooled positions.
/// </summary>
public class AssetsServiceBond(
    IBondTransactionReader bondTransactionReader,
    BondDashboardContext bondDashboardContext,
    IBondUnrealizedGainLossCalculator bondUnrealizedGainLossCalculator) : IAssetsServiceTyped
{
    private const string _bondTypeName = "Bond";
    private const string _bondsGroupName = "Bonds";

    public async Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end) =>
        [.. (await GetDailyValue(userId, start, end, bondDetailsIds: null)).Select(day => day.Value)];

    /// <summary>The value at the end of every day of the range, in the bonds' own currency, of the given bond definitions or of all of them.</summary>
    internal async Task<List<(TimeSeriesModel Value, decimal Principal)>> GetDailyValue(
        int userId, DateTime start, DateTime end, IReadOnlySet<int>? bondDetailsIds)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);
        if (start == new DateTime()) return [];

        var range = await bondTransactionReader.GetValueRange(userId, start, end);
        var walk = OwnerLedgerWalk.ForBonds(bondDetailsIds is null ? range : range.For(bondDetailsIds));
        if (walk.IsEmpty) return [];

        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, walk);
        var valuation = new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(end));

        // Every day carries an explicit value so a bond sold to zero does not keep yesterday's asset value.
        List<(TimeSeriesModel Value, decimal Principal)> series = [];
        List<MoneyFlowAmount> amounts = [], principals = [];
        foreach (var (day, positions) in walk.EachDayEnd(start, end))
        {
            amounts.Clear();
            principals.Clear();
            var missingBonds = HeldBalanceAmounts.AddBonds(amounts, day, positions.Where(p => p.Value > 0m), bondDashboardContext, valuation, principals);
            var value = new TimeSeriesModel(day, amounts.Sum(amount => amount.Amount)) { IsPriced = missingBonds.Count == 0, MissingBonds = missingBonds };
            series.Add((value, principals.Sum(principal => principal.Amount)));
        }

        return series;
    }

    public Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end, InvestmentType investmentType) =>
        investmentType == InvestmentType.Bond ? GetAssetsTimeSeries(userId, currency, start, end) : Task.FromResult(new List<TimeSeriesModel>());

    public async Task<AssetsDistributionResult> GetEndAssetsDistribution(
        int userId, Currency currency, DateTime asOfDate, CancellationToken cancellationToken = default)
    {
        var held = (await bondTransactionReader.GetPositions(userId, asOfDate, cancellationToken)).Where(p => p.Value > 0m).ToList();
        if (held.Count == 0) return new([], []);

        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, held, cancellationToken);
        var date = DateOnly.FromDateTime(asOfDate);
        var valuation = new PooledBondValuation(bondDashboardContext, date);
        List<NameValueResult> perBond = [];
        List<string> missingBonds = [];
        foreach (var position in held)
        {
            var details = bondDashboardContext.GetDetails(position.PartitionId);
            if (!valuation.TryValueOnDay(position, date, out var value))
                missingBonds.Add(details.Name);
            else if (value > 0m)
                perBond.Add(new(details.Name, value) { Kind = _bondTypeName, CurrencyCode = details.Currency.ShortName });
        }

        return new(perBond.Count == 0 && missingBonds.Count == 0
            ? []
            : [new(_bondTypeName, perBond.Sum(row => row.Value)) { IsPriced = missingBonds.Count == 0, MissingBonds = missingBonds }],
            perBond);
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

    public async Task<bool> HasAssets(int userId) =>
        (await bondTransactionReader.GetPositions(userId, DateTime.UtcNow)).Any(p => p.Value > 0m);

    public async Task<List<UnrealizedGainLossResult>> GetUnrealizedGainLossPerGroup(int userId, Currency currency, DateTime asOfDate)
    {
        var instruments = await GetUnrealizedGainLossPerInstrument(userId, currency, asOfDate);
        if (instruments.Count == 0) return [];

        // Pooled bonds belong to the owner, not to an account: one aggregate row without an account id.
        var included = instruments.Where(x => !x.IsExcludedFromTotals).ToList();
        var costBasis = included.Sum(x => x.CostBasis);
        var currentValue = included.Sum(x => x.CurrentValue ?? 0m);
        var gainLoss = new GainLoss(costBasis, currentValue);

        return [new UnrealizedGainLossResult(
            _bondsGroupName,
            costBasis,
            currentValue,
            gainLoss.Amount,
            gainLoss.Percent,
            asOfDate,
            instruments.Count - included.Count)
        {
            MissingBondNames = string.Join(", ", instruments.Where(row => !row.IsPriced).Select(row => row.InstrumentName).Distinct().Order(StringComparer.Ordinal)),
        }];
    }

    public async Task<List<UnrealizedGainLossInstrumentResult>> GetUnrealizedGainLossPerInstrument(int userId, Currency currency, DateTime asOfDate)
    {
        var held = (await bondTransactionReader.GetPositions(userId, asOfDate)).Where(p => p.Value > 0m).ToList();
        if (held.Count == 0) return [];

        var detailsById = await bondDashboardContext.LoadReferencedDetailsAsync(held.Select(p => p.PartitionId));
        List<UnrealizedGainLossInstrumentResult> results = [];
        foreach (var position in held)
        {
            detailsById.TryGetValue(position.PartitionId, out var details);

            var instrumentResult = await bondUnrealizedGainLossCalculator.CalculateAsync(position, details, currency, asOfDate);
            if (instrumentResult is not null)
                results.Add(instrumentResult);
        }

        return results;
    }
}