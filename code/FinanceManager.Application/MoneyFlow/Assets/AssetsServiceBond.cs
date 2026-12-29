using FinanceManager.Application.Dashboard;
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

    public Task<List<TimeSeriesModel>> GetAssetsTimeSeries(int userId, Currency currency, DateTime start, DateTime end) =>
        GetDailyValue(userId, start, end, bondDetailsIds: null);

    /// <summary>The value at the end of every day of the range, in the bonds' own currency, of the given bond definitions or of all of them.</summary>
    internal async Task<List<TimeSeriesModel>> GetDailyValue(int userId, DateTime start, DateTime end, IReadOnlySet<int>? bondDetailsIds)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);
        if (start == new DateTime()) return [];

        var range = await bondTransactionReader.GetValueRange(userId, start, end);
        var walk = OwnerLedgerWalk.ForBonds(bondDetailsIds is null ? range : range.For(bondDetailsIds));
        if (walk.IsEmpty) return [];

        await PooledBondValuation.LoadDetailsAsync(bondDashboardContext, walk);
        var valuation = new PooledBondValuation(bondDashboardContext, DateOnly.FromDateTime(end));

        // Every day carries an explicit value so a bond sold to zero does not keep yesterday's asset value.
        return [.. walk.EachDayEnd(start, end).Select(day => new TimeSeriesModel(
            day.Day,
            day.Positions.Where(p => p.Value > 0m).Sum(p => valuation.ValueOn(p, DateOnly.FromDateTime(day.Day)))))];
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
        var perBond = held
            .Select(p => new NameValueResult(bondDashboardContext.GetDetails(p.PartitionId).Name, valuation.ValueOnDay(p, date))
            {
                Kind = _bondTypeName,
                CurrencyCode = bondDashboardContext.GetDetails(p.PartitionId).Currency.ShortName,
            })
            .Where(r => r.Value > 0m)
            .ToList();

        return new(perBond.Count == 0 ? [] : [new(_bondTypeName, perBond.Sum(r => r.Value))], perBond);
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
        var currentValue = included.Sum(x => x.CurrentValue);
        var gainLoss = new GainLoss(costBasis, currentValue);

        return [new UnrealizedGainLossResult(
            _bondsGroupName,
            costBasis,
            currentValue,
            gainLoss.Amount,
            gainLoss.Percent,
            asOfDate,
            instruments.Count - included.Count)];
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