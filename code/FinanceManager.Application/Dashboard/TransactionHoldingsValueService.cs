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
/// The charts reuse the Portfolio value, capital and benchmark series. Those pool positions in one target currency, so each currency gets
/// its own series over only the positions denominated in it, and no position is converted.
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
        // Every read stops at the same cutoff as the headline, so future-dated trades count nowhere; the charts still run to
        // the requested end by carrying their last point.
        var end = DashboardReadCutoff.Clamp(requestedEnd, DateTime.UtcNow);
        var selected = (query.Currencies ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsVisible(string? currency) => currency is null || selected.Count == 0 || selected.Contains(currency);

        var open = await appreciation.GetByCurrencyAsync(userId, kind, end, new HashSet<string>(), ct);
        var groups = open.Where(group => IsVisible(group.Currency)).Select(ToDto).ToList();
        return kind == TransactionKind.Bond
            ? await GetBondsAsync(groups, IsVisible, userId, start, end, requestedEnd, ct)
            : await GetInvestmentsAsync(groups, IsVisible, userId, start, end, requestedEnd, ct);
    }

    // Daily series: the time-bucketed balance services date each bucket at its start but give it the bucket's last value.
    private async Task<TransactionHoldingsValueDto> GetBondsAsync(List<AssetAppreciationGroupDto> groups, Func<string?, bool> isVisible, int userId,
        DateTime start, DateTime end, DateTime chartEnd, CancellationToken ct)
    {
        // Both bond services are registered only as members of the typed collections that the aggregate services sum.
        var valueService = assets.OfType<AssetsServiceBond>().Single();
        var capitalService = balances.OfType<BondBalanceService>().Single();
        var held = (await GetBondsByCurrencyAsync(userId, start, end, ct)).Where(bonds => isVisible(bonds.Key)).ToList();

        List<HoldingsValueSeriesDto> series = [];
        foreach (var bonds in held.Where(bonds => CanChart(groups, bonds.Key)))
        {
            var ids = bonds.ToHashSet();
            var value = await valueService.GetDailyValue(userId, start, end, ids);
            var invested = await capitalService.GetDailyCapital(userId, await GetCurrencyAsync(bonds.Key, ct), start, end, ids);
            var points = HoldingsValueTimeline.Build(ToSeries(value), invested, null, chartEnd);
            if (points.Count == 0) continue;

            var unpricedDays = value.Where(point => point.Value == 0m && point.MissingBonds.Count > 0)
                .Select(point => point.DateTime.Date).ToHashSet();
            // The final point can be carried from the last valuation date to the chart end.
            var lastValuationDay = value.Count == 0 ? end.Date : value[^1].DateTime.Date;
            var missingNames = value.SelectMany(point => point.MissingBonds).Distinct().Order(StringComparer.Ordinal).ToList();
            series.Add(new(bonds.Key, [.. points.Select(point => unpricedDays.Contains(point.Date.Date > lastValuationDay ? lastValuationDay : point.Date.Date)
                ? point with { Value = null } : point)])
            {
                MissingBondNames = missingNames.Count > 0 ? string.Join(", ", missingNames) : null,
            });
        }
        return new(WithClosedCurrencies(groups, held.Select(bonds => bonds.Key)), series, null);
    }

    private async Task<TransactionHoldingsValueDto> GetInvestmentsAsync(List<AssetAppreciationGroupDto> groups, Func<string?, bool> isVisible, int userId,
        DateTime start, DateTime end, DateTime chartEnd, CancellationToken ct)
    {
        var traded = await GetListingsByCurrencyAsync(userId, start, end, ct);
        var held = traded.Where(listing => isVisible(listing.Key) && listing.Any(position => position.Held)).ToList();
        var charted = held.Where(listing => CanChart(groups, listing.Key)).ToList();
        if (charted.Count == 0) return new(WithClosedCurrencies(groups, held.Select(listing => listing.Key)), [], null);

        var benchmarkId = (await users.GetUser(userId))?.PreferredBenchmarkListingId;
        var name = benchmarkId is long id ? (await listings.Get(id, ct))?.Ticker : null;
        // An unknown listing falls back to the default benchmark, so the name follows it.
        if (name is null) benchmarkId = null;

        List<HoldingsValueSeriesDto> series = [];
        foreach (var listing in charted)
        {
            var ids = listing.Where(position => position.Held).Select(position => position.Id).ToHashSet();
            var currency = await GetCurrencyAsync(listing.Key, ct);
            var value = await valuation.GetUserValueSeriesAsync(userId, currency, start, end, ids, ct);
            var invested = await capital.GetCapitalSeriesAsync(userId, currency, start, end, ids, ct);
            // Every listing traded in the currency, so the purchase the benchmark must reach back to is the same in every range.
            var shadow = await benchmark.GetBenchmarkSeriesAsync(benchmarkId, userId, currency, start, end,
                listing.Select(position => position.Id).ToHashSet(), ct);
            AddSeries(series, listing.Key, HoldingsValueTimeline.Build(value, invested, shadow.Values, chartEnd), shadow.UnavailableReason);
        }
        return new(WithClosedCurrencies(groups, held.Select(listing => listing.Key)), series, name ?? DefaultBenchmarkName);
    }

    // Positions closed during the range count as held. One whose denomination is unknown belongs to no currency and cannot be charted.
    private async Task<List<IGrouping<string, int>>> GetBondsByCurrencyAsync(int userId, DateTime start, DateTime end, CancellationToken ct)
    {
        var range = await bondReader.GetValueRange(userId, start, end, ct);
        var ids = range.Opening.Where(p => p.Value != 0m).Select(p => p.PartitionId).Concat(range.Points.Select(p => p.PartitionId)).Distinct().ToList();
        if (ids.Count == 0) return [];

        var details = await bondContext.LoadReferencedDetailsAsync(ids, ct);
        return GroupByCurrency(ids, id => CurrencyCode(details.GetValueOrDefault(id)?.Currency?.ShortName));
    }

    // Every listing traded up to the range end, marked when it was held in the range.
    private async Task<List<IGrouping<string, (long Id, bool Held)>>> GetListingsByCurrencyAsync(int userId, DateTime start, DateTime end, CancellationToken ct)
    {
        var inputs = await trades.GetValuationInputsByUser(userId, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), ct);
        var held = inputs.OpeningPositions.Where(p => p.Quantity != 0m).Select(p => p.AssetListingId)
            .Concat(inputs.InWindowTrades.Select(t => t.AssetListingId)).ToHashSet();
        if (held.Count == 0) return [];

        var history = await trades.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(end), ct);
        var ids = held.Union(history.Select(trade => trade.AssetListingId)).ToList();

        var byId = (await listings.GetByIds(ids, ct)).ToDictionary(listing => listing.Id, listing => ListingCurrencyCode(listing.TradingCurrency));
        return GroupByCurrency(ids.Select(id => (Id: id, Held: held.Contains(id))), position => byId.GetValueOrDefault(position.Id));
    }

    private static List<IGrouping<string, TId>> GroupByCurrency<TId>(IEnumerable<TId> ids, Func<TId, string?> currencyOf) =>
        [.. ids.Select(id => (Id: id, Currency: currencyOf(id)))
            .Where(position => position.Currency is not null)
            .GroupBy(position => position.Currency!, position => position.Id)
            .OrderBy(group => group.Key, StringComparer.Ordinal)];

    // Open positions without any price have no value to draw; a line at zero would read as a total loss.
    private static bool CanChart(List<AssetAppreciationGroupDto> groups, string currency) =>
        groups.FirstOrDefault(group => group.Currency == currency) is not { ValuedPositions: 0, UnavailablePositions: > 0 };

    private static void AddSeries(List<HoldingsValueSeriesDto> series, string currency, List<HoldingsValuePointDto> points,
        string? benchmarkUnavailable = null)
    {
        if (points.Count > 0) series.Add(new(currency, points, benchmarkUnavailable));
    }

    private static List<AssetAppreciationGroupDto> WithClosedCurrencies(List<AssetAppreciationGroupDto> groups, IEnumerable<string> held) =>
        [.. groups.Concat(held.Where(currency => groups.All(group => group.Currency != currency))
                .Select(currency => new AssetAppreciationGroupDto(currency, 0m, 0m, 0, 0, 0)))
            .OrderBy(group => group.Currency, StringComparer.Ordinal)];

    private async Task<Currency> GetCurrencyAsync(string code, CancellationToken ct) =>
        await currencies.GetByCode(code, ct) ?? new Currency(0, code, code);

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
        group.ValuedPositions, group.UnavailablePositions, group.UnpricedPositions)
    { MissingBondNames = group.MissingBondNames };
}