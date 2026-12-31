using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Entities;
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
    // Short, because a download that failed for now looks the same as a history that really starts late.
    private static readonly TimeSpan _shortHistoryTtl = TimeSpan.FromMinutes(5);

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
        HashSet<DateTime> purchaseDays = [.. days];
        for (var day = start.Date > firstPurchase ? start.Date : firstPurchase; day <= end.Date; day = day.AddDays(1))
            days.Add(day);

        // Every range reads the levels up to today at least, so a range in the past sees the same published months and stored
        // prices as one that ends now, and gives its days the same values.
        var today = DateTime.UtcNow.Date;
        var readUntil = end.Date > today ? end.Date : today;
        var (levels, unavailable) = assetListingId is long listingId
            ? await GetPriceLevelsAsync(listingId, userId, targetCurrency, days, purchaseDays, start.Date, readUntil, today, ct)
            : GetInflationLevels(await inflationIndexProvider.GetIndexSeriesAsync(firstPurchase, readUntil, ct), days);
        if (unavailable is not null) return InvestmentBenchmarkSeries.Unavailable(unavailable);

        return new(await capitalSeries.GetIndexedCapitalSeriesAsync(trades, targetCurrency, start, end, levels, ct));
    }

    // A listing has no price between trading days, so its latest price stands until the next one.
    private async Task<(Dictionary<DateTime, decimal> Levels, string? Unavailable)> GetPriceLevelsAsync(long listingId, int userId,
        Currency targetCurrency, SortedSet<DateTime> days, HashSet<DateTime> purchaseDays, DateTime rangeStart, DateTime readUntil,
        DateTime today, CancellationToken ct)
    {
        var firstPurchase = days.Min;
        // A history that starts too late looks incomplete to the price provider, which would download it again for every chart.
        var shortHistoryKey = $"BENCHMARK_SHORT_HISTORY_{userId}_{listingId}_{firstPurchase:yyyyMMdd}_{ListingPriceVersion.Get(cache, listingId)}";
        if (cache.TryGetValue(shortHistoryKey, out _)) return ([], PriceHistoryTooShort);

        var quotes = await priceProvider.GetNativePriceSeriesAsync(listingId, firstPurchase.AddDays(-_closedDays), readUntil, ct);
        if (quotes.Count == 0) return ([], PricesMissing);
        if (quotes.GetValueOrDefault(firstPurchase) is not { Price: > 0m })
        {
            cache.Set(shortHistoryKey, true, _shortHistoryTtl);
            return ([], PriceHistoryTooShort);
        }

        Dictionary<string, Dictionary<DateTime, decimal>> ratesByCurrency = new(StringComparer.OrdinalIgnoreCase);
        foreach (var currency in days.Select(day => QuoteOn(day).Currency).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(currency, targetCurrency.ShortName, StringComparison.OrdinalIgnoreCase)) continue;
            ratesByCurrency[currency] = await LoadRatesAsync(new Currency(0, currency, currency), targetCurrency, days, rangeStart, today, ct);
        }

        Dictionary<DateTime, decimal> levels = [];
        foreach (var day in days)
        {
            var quote = QuoteOn(day);
            if (!ratesByCurrency.TryGetValue(quote.Currency, out var rates)) levels[day] = quote.Price;
            else if (rates.TryGetValue(day, out var rate)) levels[day] = quote.Price * rate;
            // Without its level a purchase would distort every later day. A day that is only shown is just left out, so a longer range
            // never loses the days a shorter one can show.
            else if (purchaseDays.Contains(day)) return ([], ExchangeRateMissing);
        }
        return levels.Keys.Any(day => day >= rangeStart) ? (levels, null) : ([], ExchangeRateMissing);

        // The first purchase has a usable quote, so there is always one to go back to.
        PriceQuote QuoteOn(DateTime day)
        {
            while (true)
            {
                if (quotes.GetValueOrDefault(day) is { Price: > 0m } quote) return quote;
                day = day.AddDays(-1);
            }
        }
    }

    // The rate for each day is the latest one published on it or in the closed days before it. That depends on the day alone, never on
    // the other days asked for, so it is the same in every range; a day without one is left out. Days after today use today's rate.
    // One read covers a run of days whose closed days before them touch. It then only asks for days that may be needed anyway, so
    // purchases far apart never make the providers send all the days between them. A past purchase on its own is looked up alone; a
    // shown day never is, because that lookup remembers for a while that today's rate was missing.
    private async Task<Dictionary<DateTime, decimal>> LoadRatesAsync(Currency from, Currency to, SortedSet<DateTime> days, DateTime rangeStart,
        DateTime today, CancellationToken ct)
    {
        Dictionary<DateTime, decimal?> published = [];
        var known = days.Where(day => day <= today).ToList();
        for (int first = 0, last; first < known.Count; first = last + 1)
        {
            last = first;
            while (last + 1 < known.Count && (known[last + 1] - known[last]).Days <= _closedDays + 1) last++;
            if (last == first && known[first] < rangeStart) continue;

            // The closed days before a purchase belong to the read: a provider that fails on every day of it is not asked again for a while.
            var start = known[first] < rangeStart ? known[first].AddDays(-_closedDays) : known[first];
            for (var day = start; day <= known[last]; day = day.AddDays(1)) published[day] = null;
            foreach (var (date, value) in await currencyExchangeService.GetExchangeRateAsync(from, to, start, known[last], ct))
                published[date.Date] = value;
        }

        Dictionary<DateTime, decimal> rates = [];
        foreach (var day in days)
        {
            var asOf = day > today ? today : day;
            for (var back = 0; back <= _closedDays; back++)
            {
                var date = asOf.AddDays(-back);
                if (!published.TryGetValue(date, out var rate))
                    published[date] = rate = await currencyExchangeService.GetExchangeRateAsync(from, to, date, ct);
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