using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Dashboard;

/// <summary>
/// The Transactions page value hero for one asset kind. Open positions come per currency from the Asset appreciation read, natively.
/// The chart reuses the Portfolio value, capital and benchmark series, which pool every position in one target currency. It is built
/// only when every position of the kind held at any time in the range is in that one visible currency, so no position is converted.
/// </summary>
public sealed class TransactionHoldingsValueService(
    IAssetAppreciationService appreciation,
    IEnumerable<IAssetsServiceTyped> assets,
    IEnumerable<IBalanceServiceTyped> balances,
    IBondTransactionReader bondReader,
    BondDashboardContext bondContext,
    IInvestmentTransactionRepository trades,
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
        var requestedEnd = TransactionLogQuery.AsUtc(query.End);
        // Every read stops at the same cutoff as the headline, so future-dated trades count nowhere; the chart still runs to
        // the requested end by carrying its last point.
        var end = DashboardReadCutoff.Clamp(requestedEnd, DateTime.UtcNow);
        // Read every currency once: the chart needs to know whether positions outside the selection exist.
        var all = await appreciation.GetByCurrencyAsync(userId, kind, end, new HashSet<string>(), ct);
        var selected = (query.Currencies ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var visible = all.Where(group => group.Currency is null || selected.Count == 0 || selected.Contains(group.Currency)).ToList();
        var groups = visible.Select(ToDto).ToList();

        if (all is not [{ Currency: string code }] || visible.Count != 1)
            return new(groups, [], null);

        // Positions closed during the range still feed the pooled series, so they must share the currency too.
        var heldInRange = kind == TransactionKind.Bond
            ? await GetBondCurrenciesAsync(userId, start, end, ct)
            : await GetInvestmentCurrenciesAsync(userId, start, end, ct);
        if (heldInRange.Any(held => !string.Equals(held, code, StringComparison.OrdinalIgnoreCase)))
            return new(groups, [], null);

        var currency = await currencies.GetByCode(code, ct) ?? new Currency(0, code, code);
        return kind == TransactionKind.Bond
            ? new(groups, await GetBondSeriesAsync(userId, currency, start, end, requestedEnd), null)
            : await GetInvestmentAsync(groups, userId, currency, start, end, requestedEnd, ct);
    }

    // A null entry stands for a position whose denomination is unknown.
    private async Task<IReadOnlyCollection<string?>> GetBondCurrenciesAsync(int userId, DateTime start, DateTime end, CancellationToken ct)
    {
        var range = await bondReader.GetValueRange(userId, start, end, ct);
        var ids = range.Opening.Where(p => p.Value != 0m).Select(p => p.PartitionId).Concat(range.Points.Select(p => p.PartitionId)).Distinct().ToList();
        var details = await bondContext.LoadReferencedDetailsAsync(ids, ct);
        return [.. ids.Select(id => CurrencyCode(details.GetValueOrDefault(id)?.Currency?.ShortName)).Distinct()];
    }

    private async Task<IReadOnlyCollection<string?>> GetInvestmentCurrenciesAsync(int userId, DateTime start, DateTime end, CancellationToken ct)
    {
        var inputs = await trades.GetValuationInputsByUser(userId, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), ct);
        var ids = inputs.OpeningPositions.Select(p => p.AssetListingId).Concat(inputs.InWindowTrades.Select(t => t.AssetListingId)).Distinct().ToList();
        if (ids.Count == 0) return [];

        var byId = (await listings.GetByIds(ids, ct)).ToDictionary(listing => listing.Id, listing => ListingCurrencyCode(listing.TradingCurrency));
        return [.. ids.Select(id => byId.GetValueOrDefault(id)).Distinct()];
    }

    // Daily series: the time-bucketed balance services date each bucket at its start but give it the bucket's last value.
    private async Task<List<HoldingsValuePointDto>> GetBondSeriesAsync(int userId, Currency currency, DateTime start, DateTime end,
        DateTime chartEnd)
    {
        // Both bond services are registered only as members of the typed collections that the aggregate services sum.
        var value = await assets.OfType<AssetsServiceBond>().Single().GetAssetsTimeSeries(userId, currency, start, end);
        var invested = await balances.OfType<BondBalanceService>().Single().GetDailyCapital(userId, currency, start, end);
        return HoldingsValueTimeline.Build(ToSeries(value), invested, null, chartEnd);
    }

    private async Task<TransactionHoldingsValueDto> GetInvestmentAsync(List<AssetAppreciationGroupDto> groups, int userId, Currency currency,
        DateTime start, DateTime end, DateTime chartEnd, CancellationToken ct)
    {
        var listingId = (await users.GetUser(userId))?.PreferredBenchmarkListingId;
        var name = listingId is long id ? (await listings.Get(id, ct))?.Ticker : null;
        // An unknown listing falls back to the default benchmark, so the name follows it.
        if (name is null) listingId = null;

        var value = await valuation.GetUserValueSeriesAsync(userId, currency, start, end, ct);
        var invested = await capital.GetCapitalSeriesAsync(userId, currency, start, end, ct);
        var shadow = await benchmark.GetBenchmarkSeriesAsync(listingId, userId, currency, start, end, ct);
        return new(groups, HoldingsValueTimeline.Build(value, invested, shadow, chartEnd), name ?? DefaultBenchmarkName);
    }

    private static string? CurrencyCode(string? code)
    {
        var trimmed = code?.Trim().ToUpperInvariant();
        return trimmed is { Length: 3 } && trimmed.All(char.IsAsciiLetter) ? trimmed : null;
    }

    // Quote units such as GBX are valued in their major currency, as in the Asset appreciation groups.
    private static string? ListingCurrencyCode(string? code) =>
        code?.Trim() is string trimmed && DefaultCurrency.MinorQuoteUnits.TryGetValue(trimmed, out var major) ? major : CurrencyCode(code);

    private static Dictionary<DateTime, decimal> ToSeries(List<TimeSeriesModel> series) =>
        series.GroupBy(point => point.DateTime).ToDictionary(group => group.Key, group => group.Last().Value);

    private static AssetAppreciationGroupDto ToDto(AssetAppreciationGroup group) => new(group.Currency, group.CapitalValue, group.CurrentValue,
        group.ValuedPositions, group.UnavailablePositions, group.UnpricedPositions);
}