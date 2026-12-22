using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Application.Portfolio.Valuation;

/// <summary>
/// Builds a contribution-matched shadow portfolio that invests the owner's pooled cash flows in a benchmark
/// (a listing or the default inflation index) instead of the owner's own holdings.
/// </summary>
internal class InvestmentBenchmarkService(
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentPriceProvider priceProvider,
    IInflationIndexProvider inflationIndexProvider) : IInvestmentBenchmarkService
{
    public Task<IReadOnlyDictionary<DateTime, decimal>> GetBenchmarkSeriesAsync(
        long? assetListingId,
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default) =>
        BuildSeriesAsync(assetListingId, userId, targetCurrency, start, end, contributingListingIds: null, ct);

    public Task<IReadOnlyDictionary<DateTime, decimal>> GetBenchmarkSeriesAsync(long? assetListingId, int userId, Currency targetCurrency,
        DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct) =>
        BuildSeriesAsync(assetListingId, userId, targetCurrency, start, end, listingIds, ct);

    private async Task<IReadOnlyDictionary<DateTime, decimal>> BuildSeriesAsync(long? assetListingId, int userId, Currency targetCurrency,
        DateTime start, DateTime end, IReadOnlySet<long>? contributingListingIds, CancellationToken ct)
    {
        if (userId == 0 || start == default || end == default || end < start)
            return new Dictionary<DateTime, decimal>();

        var startDate = start.Date;
        var endDate = end.Date;
        var startDateOnly = DateOnly.FromDateTime(startDate);
        var endDateOnly = DateOnly.FromDateTime(endDate);

        var inputs = await transactionRepository.GetValuationInputsByUser(userId, startDateOnly, endDateOnly, ct);
        if (contributingListingIds is not null) inputs = inputs.For(contributingListingIds);
        if (inputs.OpeningPositions.Count == 0 && inputs.InWindowTrades.Count == 0)
            return new Dictionary<DateTime, decimal>();

        var index = assetListingId is long listingId
            ? ToDailySeries(
                await priceProvider.GetPricePerUnitSeriesAsync(listingId, targetCurrency, start, end, ct),
                startDate,
                endDate)
            : ToDailySeries(
                ContinueAtYearlyPace(await inflationIndexProvider.GetIndexSeriesAsync(start, end, ct), endDate),
                startDate,
                endDate,
                interpolate: true);
        if (index.Count == 0) return new Dictionary<DateTime, decimal>();

        var relevantListingIds = inputs.OpeningPositions
            .Select(p => p.AssetListingId)
            .Union(inputs.InWindowTrades.Select(t => t.AssetListingId))
            .Distinct()
            .ToList();

        // Contributions are measured at the same market prices the owner's own value series uses,
        // so a day's contribution equals the value that trade added to the portfolio that day.
        var priceSeries = new Dictionary<long, Dictionary<DateTime, decimal>>();
        foreach (var id in relevantListingIds)
        {
            // Benchmarking against an instrument the owner also holds would otherwise fetch that
            // listing's prices twice over the same range — the benchmark's own series is identical.
            priceSeries[id] = assetListingId == id
                ? index
                : ToDailySeries(
                    await priceProvider.GetPricePerUnitSeriesAsync(id, targetCurrency, start, end, ct),
                    startDate,
                    endDate);
        }

        return BuildContributionMatchedSeries(inputs, index, priceSeries, startDate, endDate);
    }

    // Both the benchmark index and instrument prices are published on their own calendars — monthly
    // for inflation, trading days for a listing. A listing has no price between trading days, so its
    // latest level is carried forward across the gaps. Inflation accrues continuously and is only
    // measured monthly, so its gaps are interpolated linearly. Days after the last point keep its level.
    // Days before the first point take that first level, which keeps a range that opens on a weekend or
    // ahead of the first print from dropping its opening value.
    private static Dictionary<DateTime, decimal> ToDailySeries(
        IReadOnlyDictionary<DateTime, decimal> raw,
        DateTime startDate,
        DateTime endDate,
        bool interpolate = false)
    {
        var result = new Dictionary<DateTime, decimal>();
        var published = raw
            .Where(x => x.Value > 0)
            .Select(x => (Date: x.Key.Date, x.Value))
            .OrderBy(x => x.Date)
            .ToList();
        if (published.Count == 0) return result;

        var next = 0;
        var level = published[0].Value;
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            while (next < published.Count && published[next].Date <= date)
                level = published[next++].Value;

            result[date] = interpolate && next > 0 && next < published.Count
                ? Interpolate(published[next - 1], published[next], date)
                : level;
        }

        return result;
    }

    // Inflation is published weeks after its month ends, and prices do not stand still until then. The
    // average pace of the last twelve months estimates the missing days; a full year evens out the
    // seasonal swings of single months, so without one the last level stands. The estimate gives way to
    // the real level once it is published.
    private static IReadOnlyDictionary<DateTime, decimal> ContinueAtYearlyPace(
        IReadOnlyDictionary<DateTime, decimal> published,
        DateTime endDate)
    {
        if (published.Count == 0) return published;

        var last = published.MaxBy(x => x.Key);
        var yearEarlier = last.Key.AddYears(-1);
        if (last.Key >= endDate || !published.TryGetValue(yearEarlier, out var levelYearEarlier)) return published;

        var estimate = last.Value
            + (last.Value - levelYearEarlier) * (endDate - last.Key).Days / (last.Key - yearEarlier).Days;
        return new Dictionary<DateTime, decimal>(published) { [endDate] = estimate };
    }

    private static decimal Interpolate(
        (DateTime Date, decimal Value) from,
        (DateTime Date, decimal Value) to,
        DateTime date) =>
        from.Value + (to.Value - from.Value) * (date - from.Date).Days / (to.Date - from.Date).Days;

    // Fold the owner's cash flows into benchmark units: seed with whatever the owner already held
    // when the range opened, then buy or sell units as trades move money in and out.
    private static Dictionary<DateTime, decimal> BuildContributionMatchedSeries(
        IInvestmentTransactionRepository.UserValuationInputs inputs,
        IReadOnlyDictionary<DateTime, decimal> index,
        IReadOnlyDictionary<long, Dictionary<DateTime, decimal>> priceSeries,
        DateTime startDate,
        DateTime endDate)
    {
        var byDate = inputs.InWindowTrades
            .GroupBy(t => t.TradeDate.ToDateTime(TimeOnly.MinValue))
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(t => t.AssetListingId)
                    .Select(l => (ListingId: l.Key, Quantity: l.Sum(t => t.SignedQuantity)))
                    .ToList());

        var openingValue = inputs.OpeningPositions
            .Sum(p => p.Quantity * PriceOn(priceSeries, p.AssetListingId, startDate));

        var result = new Dictionary<DateTime, decimal>();
        decimal units = 0m;

        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            var level = index[date];

            if (date == startDate && openingValue > 0m)
                units += openingValue / level;

            if (byDate.TryGetValue(date, out var dayTrades))
            {
                var contribution = dayTrades.Sum(t => t.Quantity * PriceOn(priceSeries, t.ListingId, date));
                if (contribution != 0m) units += contribution / level;
            }

            var value = units * level;
            if (value > 0m) result[date] = value;
        }

        return result;
    }

    private static decimal PriceOn(
        IReadOnlyDictionary<long, Dictionary<DateTime, decimal>> priceSeries,
        long listingId,
        DateTime date) =>
        priceSeries.TryGetValue(listingId, out var series) && series.TryGetValue(date, out var price)
            ? price
            : 0m;
}