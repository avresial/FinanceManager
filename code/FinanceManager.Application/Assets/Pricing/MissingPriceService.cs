using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.Assets.Pricing;

public sealed class MissingPriceService(IMissingPriceRepository repository)
{
    private const int ExchangePriceEvidenceWindowDays = 7;

    public async Task<MissingPriceMonth> ReadMonth(DateOnly month, DateOnly today, CancellationToken ct)
    {
        var start = AtMidnight(month);
        var end = AtMidnight(month.AddMonths(1));
        var elapsed = today < month.AddMonths(1) ? today : month.AddMonths(1);
        var closures = await repository.ReadClosures(month, month.AddMonths(1), ct);
        var accepted = await repository.ReadAcceptedDays(month, month.AddMonths(1), ct);
        var held = await repository.ReadHeldDays(start, AtMidnight(elapsed), ct);
        var ids = held.Keys.ToArray();
        var listingIds = ids.Concat(accepted.Select(row => row.ListingId)).Distinct().ToArray();
        List<AssetListing> listings = listingIds.Length == 0 ? [] : await repository.ReadListings(listingIds, ct);
        var prior = (ids.Length == 0 ? [] : await repository.ReadPriorQuotes(ids, start, ct)).ToDictionary(quote => quote.AssetListingId);
        var quotes = (ids.Length == 0 ? [] : await repository.ReadQuotes(ids, start, end, ct)).ToLookup(quote => quote.AssetListingId);
        var boundaries = (ids.Length == 0 ? [] : await repository.ReadBoundaryMarketQuotes(ids, start, end, ct))
            .ToLookup(quote => quote.AssetListingId);
        var closedDays = closures.ToHashSet();
        var keptDays = accepted.ToHashSet();
        List<Candidate> candidates = [];
        foreach (var listing in listings.Where(listing => held.ContainsKey(listing.Id)))
        {
            ct.ThrowIfCancellationRequested();
            var listingQuotes = quotes[listing.Id];
            var daily = listingQuotes.BestPerDay();
            var previous = prior.GetValueOrDefault(listing.Id);
            var symbols = listing.MarketDataSymbols.Where(symbol => symbol.IsEnabled).ToArray();
            var automatic = listingQuotes.Where(quote => !quote.IsManual()).Concat(boundaries[listing.Id])
                .OrderBy(quote => quote.PriceTime).ToList();

            for (var day = month; day < elapsed; day = day.AddDays(1))
            {
                var date = AtMidnight(day);
                if (daily.TryGetValue(date, out var quote))
                {
                    previous = quote;
                    continue;
                }

                if (!MarketCalendar.IsMarketDay(date) || (held[listing.Id] & (1u << (day.DayNumber - month.DayNumber))) == 0
                    || keptDays.Contains(new(listing.Id, day))
                    || (listing.ExchangeMic is string mic && closedDays.Contains(new(mic, day))))
                    continue;

                var sources = SourcesWithoutPrice(symbols, automatic, date);
                PriorListingPrice? lastPrice = previous is null ? null
                    : new(DateOnly.FromDateTime(previous.PriceTime.UtcDateTime), previous.Price, previous.Currency);
                candidates.Add(new(listing.ExchangeMic, new(listing.Id, day, lastPrice), sources));
            }
        }

        var exchangeDays = await ReadExchangeDaysWithoutPrices(candidates, start, end, ct);
        var groups = candidates.GroupBy(gap => GroupKey(gap, exchangeDays))
            .OrderBy(group => group.Key.Cause).ThenBy(group => group.Key.Provider).ThenBy(group => group.Key.Mic, StringComparer.Ordinal)
            .Select(group => new MissingPriceGroup(group.Key.Cause, group.Key.Provider, group.Key.Mic,
                [.. group.Select(gap => gap.Day).OrderBy(day => day.Day).ThenBy(day => day.ListingId)]))
            .ToArray();
        var missingIds = candidates.Select(gap => gap.Day.ListingId).Concat(accepted.Select(row => row.ListingId)).ToHashSet();
        var metadata = listings.Where(listing => missingIds.Contains(listing.Id)).OrderBy(listing => listing.Id)
            .Select(listing => new MissingPriceListing(listing.Id, listing.Asset.Name, listing.Ticker, listing.ExchangeMic,
                listing.ExchangeName, listing.TradingCurrency,
                [.. listing.MarketDataSymbols.Where(symbol => symbol.IsEnabled).Select(symbol => symbol.Provider).Distinct().Order()]))
            .ToArray();
        return new(groups, metadata, [.. closures.OrderBy(row => row.Day).ThenBy(row => row.ExchangeMic, StringComparer.Ordinal)],
            [.. accepted.OrderBy(row => row.Day).ThenBy(row => row.ListingId)]);
    }

    /// <summary>
    /// Days on which an exchange as a whole had no prices. At least two of its listings need evidence, and either two
    /// providers agree or the only one gave a price elsewhere that day, which rules out an outage of that provider.
    /// </summary>
    private async Task<HashSet<ExchangePriceClosure>> ReadExchangeDaysWithoutPrices(
        List<Candidate> candidates, DateTime start, DateTime end, CancellationToken ct)
    {
        var possible = candidates.Where(gap => gap.ExchangeMic is not null && gap.Sources.Length > 0)
            .GroupBy(gap => new ExchangePriceClosure(gap.ExchangeMic!, gap.Day.Day))
            .Where(day => day.Skip(1).Any())
            .Select(day => (day.Key, Providers: day.SelectMany(gap => gap.Sources).Distinct().ToArray()))
            .ToList();
        if (possible.Count == 0) return [];

        // Every listing in the catalog counts here, held or not: one price disproves the absence for its exchange.
        var activity = await repository.ReadExchangeMarketDays(
            start.AddDays(-ExchangePriceEvidenceWindowDays), end.AddDays(ExchangePriceEvidenceWindowDays), ct);
        var pricedExchanges = activity.Select(row => new ExchangePriceClosure(row.ExchangeMic, row.Day)).ToHashSet();
        var workingProviders = activity.Select(row => (row.Provider, row.Day)).ToHashSet();
        return possible
            .Where(day => !pricedExchanges.Contains(day.Key)
                && (day.Providers.Length > 1 || workingProviders.Contains((day.Providers[0], day.Key.Day)))
                && HasNearbyPricesOnBothSides(day.Key, day.Providers, activity))
            .Select(day => day.Key).ToHashSet();
    }

    private static bool HasNearbyPricesOnBothSides(
        ExchangePriceClosure gap,
        MarketDataProvider[] providers,
        List<ExchangePriceActivity> activity)
    {
        var windowStart = gap.Day.AddDays(-ExchangePriceEvidenceWindowDays);
        var windowEnd = gap.Day.AddDays(ExchangePriceEvidenceWindowDays);
        return providers.Any(provider =>
            activity.Any(row => row.ExchangeMic == gap.ExchangeMic && row.Provider == provider
                && row.Day >= windowStart && row.Day < gap.Day)
            && activity.Any(row => row.ExchangeMic == gap.ExchangeMic && row.Provider == provider
                && row.Day > gap.Day && row.Day <= windowEnd));
    }

    private static MarketDataProvider[] SourcesWithoutPrice(
        MarketDataSymbol[] symbols, List<PriceQuote> automatic, DateTime day)
    {
        if (symbols.Length == 0 || automatic.Count == 0) return [];

        var before = automatic.FindLast(quote => quote.PriceTime.UtcDateTime.Date < day)?.PriceTime.UtcDateTime.Date;
        var after = automatic.Find(quote => quote.PriceTime.UtcDateTime.Date > day)?.PriceTime.UtcDateTime.Date;
        return [.. symbols.Where(symbol =>
                symbol.PricesAskedFrom is DateOnly from && AtMidnight(from) <= day
                && symbol.PricesAskedAt is DateTimeOffset answered && PriceGaps.PublicationWindowElapsed(day, answered)
                && automatic.Any(quote => quote.MarketDataSymbolId == symbol.Id && quote.Provider == symbol.Provider
                    && (quote.PriceTime.UtcDateTime.Date == before || quote.PriceTime.UtcDateTime.Date == after)))
            .Select(symbol => symbol.Provider).Distinct().Order()];
    }

    private static (MissingPriceCause Cause, MarketDataProvider? Provider, string? Mic) GroupKey(
        Candidate gap, HashSet<ExchangePriceClosure> exchangeDays)
    {
        if (gap.ExchangeMic is string mic && exchangeDays.Contains(new(mic, gap.Day.Day)))
            return (MissingPriceCause.ExchangeWithoutPrices, null, mic);

        if (gap.Sources.Length == 1) return (MissingPriceCause.SourceGaveNoPrice, gap.Sources[0], null);
        return (MissingPriceCause.Unknown, null, null);
    }

    public Task<string?> SaveDecisions(DateOnly month, DateOnly today, MissingPriceDecisions request, CancellationToken ct)
    {
        if (request.Closures is null || request.AcceptedDays is null)
            return Task.FromResult<string?>("Send both closures and acceptedDays arrays.");
        var count = (long)request.Closures.Count + request.AcceptedDays.Count;
        if (count is 0 or > MissingPriceDecisions.MaxRows)
            return Task.FromResult<string?>($"Send between 1 and {MissingPriceDecisions.MaxRows} decisions.");

        var end = month.AddMonths(1);
        if (request.Closures.Any(row => row is null || !ValidExchange(row.ExchangeMic) || !ValidDay(row.Day))
            || request.AcceptedDays.Any(row => row is null || row.ListingId <= 0 || !ValidDay(row.Day)))
            return Task.FromResult<string?>("Use a catalog exchange code or positive listing id and a past weekday in the requested month.");

        return repository.SaveDecisions(month, end, request, ct);

        bool ValidDay(DateOnly day) => day >= month && day < end && day < today && MarketCalendar.IsMarketDay(AtMidnight(day));
    }

    private static bool ValidExchange(string value) =>
        value is { Length: > 0 and <= 16 } && !string.IsNullOrWhiteSpace(value);

    private static DateTime AtMidnight(DateOnly day) => day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    private sealed record Candidate(string? ExchangeMic, MissingPriceDay Day, MarketDataProvider[] Sources);
}