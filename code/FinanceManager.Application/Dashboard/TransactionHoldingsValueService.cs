using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;

namespace FinanceManager.Application.Dashboard;

/// <summary>
/// The Transactions page value hero for one asset kind. Open positions come per currency from the Asset appreciation read, natively.
/// The chart reuses the Portfolio value, capital and benchmark series, which pool every position in one target currency. It is built
/// only when all open positions share one visible currency, so no position is converted.
/// </summary>
public sealed class TransactionHoldingsValueService(
    IAssetAppreciationService appreciation,
    IEnumerable<IBalanceServiceTyped> balances,
    IInvestmentValuationService valuation,
    IInvestmentCapitalSeriesService capital,
    IInvestmentBenchmarkService benchmark,
    ICurrencyRepository currencies,
    IUserRepository users,
    IAssetListingRepository listings)
{
    /// <summary>Shown for the default benchmark, which grows the same contributions with Polish inflation.</summary>
    public const string DefaultBenchmarkName = "Capital + inflation";

    public async Task<TransactionHoldingsValueDto> GetAsync(int userId, TransactionKind kind, TransactionLogQuery query, CancellationToken ct)
    {
        if (kind is not (TransactionKind.Bond or TransactionKind.Investment))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Only bonds and investments have a value hero.");

        var start = TransactionLogQuery.AsUtc(query.Start);
        var end = TransactionLogQuery.AsUtc(query.End);
        // Read every currency once: the chart needs to know whether positions outside the selection exist.
        var all = await appreciation.GetByCurrencyAsync(userId, kind, end, new HashSet<string>(), ct);
        var selected = (query.Currencies ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var visible = all.Where(group => group.Currency is null || selected.Count == 0 || selected.Contains(group.Currency)).ToList();
        var groups = visible.Select(ToDto).ToList();

        if (all is not [{ Currency: string code }] || visible.Count != 1)
            return new(groups, [], null);

        var currency = await currencies.GetByCode(code, ct) ?? new Currency(0, code, code);
        return kind == TransactionKind.Bond
            ? new(groups, await GetBondSeriesAsync(userId, currency, start, end), null)
            : await GetInvestmentAsync(groups, userId, currency, start, end, ct);
    }

    private async Task<List<HoldingsValuePointDto>> GetBondSeriesAsync(int userId, Currency currency, DateTime start, DateTime end)
    {
        // The bond balance service is registered only as one of the typed balance services that the aggregate sums.
        var bonds = balances.OfType<BondBalanceService>().Single();
        var value = await bonds.GetClosingBalance(userId, currency, start, end);
        var invested = await bonds.GetCapital(userId, currency, start, end);
        return HoldingsValueTimeline.Build(ToSeries(value), ToSeries(invested), null, end);
    }

    private async Task<TransactionHoldingsValueDto> GetInvestmentAsync(List<AssetAppreciationGroupDto> groups, int userId, Currency currency,
        DateTime start, DateTime end, CancellationToken ct)
    {
        var listingId = (await users.GetUser(userId))?.PreferredBenchmarkListingId;
        var name = listingId is long id ? (await listings.Get(id, ct))?.Ticker : null;
        // An unknown listing falls back to the default benchmark, so the name follows it.
        if (name is null) listingId = null;

        var value = await valuation.GetUserValueSeriesAsync(userId, currency, start, end, ct);
        var invested = await capital.GetCapitalSeriesAsync(userId, currency, start, end, ct);
        var shadow = await benchmark.GetBenchmarkSeriesAsync(listingId, userId, currency, start, end, ct);
        return new(groups, HoldingsValueTimeline.Build(value, invested, shadow, end), name ?? DefaultBenchmarkName);
    }

    private static Dictionary<DateTime, decimal> ToSeries(List<TimeSeriesModel> series) =>
        series.GroupBy(point => point.DateTime).ToDictionary(group => group.Key, group => group.Last().Value);

    private static AssetAppreciationGroupDto ToDto(AssetAppreciationGroup group) => new(group.Currency, group.CapitalValue, group.CurrentValue,
        group.ValuedPositions, group.UnavailablePositions, group.UnpricedPositions);
}