using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Shared;

namespace FinanceManager.Application.Assets.Pricing;

public sealed class MissingPriceService(IMissingPriceRepository repository)
{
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

        // A venue-wide absence needs evidence from at least two listings and two independent providers.
        // Quotes elsewhere in the catalog can disprove the absence even when the listing is unheld.
        var possibleExchangeDays = candidates.Where(gap => gap.ExchangeMic is not null && gap.Sources.Length > 0)
            .GroupBy(gap => new ExchangePriceClosure(gap.ExchangeMic!, gap.Day.Day))
            .Where(day => day.Count() > 1 && day.SelectMany(gap => gap.Sources).Distinct().Skip(1).Any())
            .Select(day => day.Key).ToHashSet();
        if (possibleExchangeDays.Count > 0)
        {
            var exchanges = possibleExchangeDays.Select(day => day.ExchangeMic).Distinct().ToArray();
            possibleExchangeDays.ExceptWith(await repository.ReadExchangeMarketDays(exchanges, start, end, ct));
        }

        var groups = candidates.GroupBy(gap => GroupKey(gap, possibleExchangeDays))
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