using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Portfolio.Valuation.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Portfolio.Valuation;

/// <summary>
/// Puts the money of the capital series into a benchmark (a listing or the default inflation index). This service supplies the
/// benchmark's level on every day that needs one; <see cref="IInvestmentCapitalSeriesService"/> replays the trades on those levels.
/// </summary>
internal class InvestmentBenchmarkService(
    IInvestmentTransactionRepository transactionRepository,
    IInvestmentCapitalSeriesService capitalSeries,
    IInvestmentPriceProvider priceProvider,
    ICurrencyExchangeService currencyExchangeService,
    IInflationIndexProvider inflationIndexProvider,
    IMemoryCache cache) : IInvestmentBenchmarkService
{
    public const string InflationHistoryTooShort = "Benchmark unavailable: inflation figures don't go back to your first purchase.";
    public const string InflationMissing = "Benchmark unavailable: inflation figures couldn't be loaded.";
    public const string PriceHistoryTooShort = "Benchmark unavailable: its prices don't go back to your first purchase.";
    public const string PricesMissing = "Benchmark unavailable: no prices were found for it.";
    public const string ExchangeRateMissing = "Benchmark unavailable: an exchange rate for its prices is missing.";

    // Markets and rate providers close over weekends and holidays, so a day can take its level from up to this many days before.
    private const int _closedDays = 7;
    private static readonly TimeSpan _shortHistoryTtl = TimeSpan.FromHours(1);

    public Task<InvestmentBenchmarkSeries> GetBenchmarkSeriesAsync(
        long? assetListingId,
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default) =>
        BuildSeriesAsync(assetListingId, userId, targetCurrency, start, end, contributingListingIds: null, ct);

    public Task<InvestmentBenchmarkSeries> GetBenchmarkSeriesAsync(long? assetListingId, int userId, Currency targetCurrency,
        DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct) =>
        BuildSeriesAsync(assetListingId, userId, targetCurrency, start, end, listingIds, ct);

    private async Task<InvestmentBenchmarkSeries> BuildSeriesAsync(long? assetListingId, int userId, Currency targetCurrency,
        DateTime start, DateTime end, IReadOnlySet<long>? contributingListingIds, CancellationToken ct)
    {
        if (userId == 0 || start == default || end == default || end < start) return InvestmentBenchmarkSeries.Empty;

        var trades = await transactionRepository.GetCapitalFlowInputsByUser(userId, DateOnly.FromDateTime(end), ct);
        if (contributingListingIds is not null) trades = [.. trades.Where(trade => contributingListingIds.Contains(trade.AssetListingId))];

        // The benchmark's level counts on the purchase dates and on the days shown, never on the days between them.
        var days = new SortedSet<DateTime>(trades
            .Where(trade => trade.Type == InvestmentTransactionType.Buy && trade.Quantity > 0m)
            .Select(trade => trade.TradeDate.ToDateTime(TimeOnly.MinValue)));
        if (days.Count == 0) return InvestmentBenchmarkSeries.Empty;

        var firstPurchase = days.Min;
        for (var day = start.Date > firstPurchase ? start.Date : firstPurchase; day <= end.Date; day = day.AddDays(1))
            days.Add(day);

        // Every range reads the levels up to today at least, so a range in the past sees the same published months and stored
        // prices as one that ends now, and gives its days the same values.
        var readUntil = end.Date > DateTime.UtcNow.Date ? end.Date : DateTime.UtcNow.Date;
        var (levels, unavailable) = assetListingId is long listingId
            ? await GetPriceLevelsAsync(listingId, userId, targetCurrency, days, start.Date, readUntil, ct)
            : GetInflationLevels(await inflationIndexProvider.GetIndexSeriesAsync(firstPurchase, readUntil, ct), days);
        if (unavailable is not null) return InvestmentBenchmarkSeries.Unavailable(unavailable);

        return new(await capitalSeries.GetIndexedCapitalSeriesAsync(trades, targetCurrency, start, end, levels, ct));
    }

    // A listing has no price between trading days, so its latest price stands until the next one.
    private async Task<(Dictionary<DateTime, decimal> Levels, string? Unavailable)> GetPriceLevelsAsync(long listingId, int userId,
        Currency targetCurrency, SortedSet<DateTime> days, DateTime rangeStart, DateTime readUntil, CancellationToken ct)
    {
        var firstPurchase = days.Min;
        // A history that starts too late looks incomplete to the price provider, which would download it again for every chart.
        var shortHistoryKey = $"BENCHMARK_SHORT_HISTORY_{userId}_{listingId}_{firstPurchase:yyyyMMdd}";
        if (cache.TryGetValue(shortHistoryKey, out _)) return ([], PriceHistoryTooShort);

        var quotes = await priceProvider.GetNativePriceSeriesAsync(listingId, firstPurchase.AddDays(-_closedDays), readUntil, ct);
        if (quotes.Count == 0) return ([], PricesMissing);
        if (quotes.GetValueOrDefault(firstPurchase) is not { Price: > 0m })
        {
            cache.Set(shortHistoryKey, true, _shortHistoryTtl);
            return ([], PriceHistoryTooShort);
        }

        Dictionary<string, Dictionary<DateTime, decimal>> ratesByCurrency = new(StringComparer.OrdinalIgnoreCase);
        foreach (var currency in days.Select(day => quotes.GetValueOrDefault(day)?.Currency).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(currency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase)) continue;
            ratesByCurrency[currency] = await LoadRatesAsync(new Currency(0, currency, currency), targetCurrency, days, rangeStart, ct);
        }

        Dictionary<DateTime, decimal> levels = [];
        var level = 0m;
        foreach (var day in days)
        {
            if (quotes.GetValueOrDefault(day) is { Price: > 0m } quote)
            {
                if (!ratesByCurrency.TryGetValue(quote.Currency, out var rates)) level = quote.Price;
                else if (rates.TryGetValue(day, out var rate)) level = quote.Price * rate;
                // Only today's rate can still be on its way; the last level stands until it is published.
                else if (day < DateTime.UtcNow.Date) return ([], ExchangeRateMissing);
            }
            if (level == 0m) return ([], ExchangeRateMissing);
            levels[day] = level;
        }
        return (levels, null);
    }

    // One read covers the days shown. Purchases before them are looked up one by one: reading every day back to the first purchase
    // would ask the providers again, for every chart, for all the weekends on which they never publish a rate.
    private async Task<Dictionary<DateTime, decimal>> LoadRatesAsync(Currency from, Currency to, SortedSet<DateTime> days, DateTime rangeStart,
        CancellationToken ct)
    {
        Dictionary<DateTime, decimal> rates = [];
        var shown = days.Where(day => day >= rangeStart).ToList();
        if (shown.Count > 0)
        {
            foreach (var (date, value) in await currencyExchangeService.GetExchangeRateAsync(from, to, shown[0], shown[^1], ct))
            {
                if (value is > 0m) rates[date.Date] = value.Value;
            }
        }

        foreach (var day in days.Where(day => day < DateTime.UtcNow.Date && !rates.ContainsKey(day)))
        {
            for (var back = 0; back <= _closedDays; back++)
            {
                var date = day.AddDays(-back);
                decimal? rate = rates.TryGetValue(date, out var known) ? known
                    : shown.Count > 0 && date >= shown[0] ? null // The read above already found none.
                    : await currencyExchangeService.GetExchangeRateAsync(from, to, date, ct);
                if (rate is not > 0m) continue;
                rates[day] = rate.Value;
                break;
            }
        }
        return rates;
    }

    // Inflation accrues continuously and is only measured monthly, so the days between two published months are interpolated.
    // It is published weeks after its month ends, and prices do not stand still until then: the average pace of the last twelve
    // months estimates the days after the last month. A full year evens out the seasonal swings of single months, so without one
    // the last level stands. The estimate gives way to the real level once it is published.
    private static (Dictionary<DateTime, decimal> Levels, string? Unavailable) GetInflationLevels(
        IReadOnlyDictionary<DateTime, decimal> index, SortedSet<DateTime> days)
    {
        var published = index.Where(x => x.Value > 0m).Select(x => (Date: x.Key.Date, x.Value)).OrderBy(x => x.Date).ToList();
        if (published.Count == 0) return ([], InflationMissing);
        if (published[0].Date > days.Min) return ([], InflationHistoryTooShort);

        var last = published[^1];
        var yearEarlier = published.FirstOrDefault(x => x.Date == last.Date.AddYears(-1));
        var from = yearEarlier.Value > 0m ? yearEarlier : last with { Date = last.Date.AddDays(-1) };

        Dictionary<DateTime, decimal> levels = [];
        var next = 0;
        foreach (var day in days)
        {
            while (next < published.Count && published[next].Date <= day) next++;
            levels[day] = next < published.Count
                ? published[next - 1].Value + Growth(published[next - 1], published[next], day)
                : last.Value + Growth(from, last, day);
        }
        return (levels, null);

        // What the pace between two levels adds from the last published level before the day.
        decimal Growth((DateTime Date, decimal Value) start, (DateTime Date, decimal Value) end, DateTime day) =>
            (end.Value - start.Value) * (day - published[next - 1].Date).Days / (end.Date - start.Date).Days;
    }
}