using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Assets.Repositories;

public sealed class MissingPriceRepository(AppDbContext context) : IMissingPriceRepository
{
    public async Task<IReadOnlyDictionary<long, uint>> ReadHeldDays(DateTime start, DateTime end, CancellationToken ct)
    {
        // Collapse all earlier trades into one opening balance per owner/listing, plus one net delta per in-month day.
        var changes = await context.InvestmentTransactions
            .Where(trade => trade.PostingDate < end)
            .GroupBy(trade => new
            {
                trade.AssetListingId,
                trade.UserId,
                Day = trade.PostingDate < start ? start : trade.PostingDate
            })
            .Select(group => new
            {
                group.Key.AssetListingId,
                group.Key.UserId,
                group.Key.Day,
                Delta = group.Sum(trade => trade.Type == InvestmentTransactionType.Buy ? trade.Quantity : -trade.Quantity)
            })
            .ToListAsync(ct);

        Dictionary<long, uint> heldDays = [];
        foreach (var owner in changes.GroupBy(change => (change.AssetListingId, change.UserId)))
        {
            ct.ThrowIfCancellationRequested();
            var listingId = owner.Key.AssetListingId;
            var days = heldDays.GetValueOrDefault(listingId);
            decimal balance = 0;
            var previousDay = start;
            foreach (var change in owner.OrderBy(change => change.Day))
            {
                if (balance > 0) days |= DayRange(start, previousDay, change.Day);
                balance += change.Delta;
                previousDay = change.Day;
            }

            if (balance > 0) days |= DayRange(start, previousDay, end);
            if (days != 0) heldDays[listingId] = days;
        }

        return heldDays;
    }

    private static uint DayRange(DateTime start, DateTime from, DateTime until) =>
        ((1u << (until - start).Days) - 1) ^ ((1u << (from - start).Days) - 1);

    public Task<List<AssetListing>> ReadListings(long[] ids, CancellationToken ct) =>
        context.AssetListings.AsNoTracking().Where(listing => ids.Contains(listing.Id))
            .Include(listing => listing.Asset).Include(listing => listing.MarketDataSymbols).ToListAsync(ct);

    public Task<List<PriceQuote>> ReadQuotes(long[] ids, DateTime start, DateTime end, CancellationToken ct) =>
        context.PriceQuotes.AsNoTracking()
            .Where(quote => ids.Contains(quote.AssetListingId) && quote.PriceTime >= start && quote.PriceTime < end && quote.Price > 0)
            .Include(quote => quote.MarketDataSymbol).ToListAsync(ct);

    public Task<List<PriceQuote>> ReadPriorQuotes(long[] ids, DateTime start, CancellationToken ct)
    {
        // Find one winning quote id with an indexed probe per listing inside a single database command.
        var orderedQuotes = context.PriceQuotes.AsNoTracking()
            .Where(quote => quote.PriceTime < start && quote.Price > 0).BestFirst();
        return (from listing in context.AssetListings
                where ids.Contains(listing.Id)
                let winningId = orderedQuotes.Where(quote => quote.AssetListingId == listing.Id)
                    .Select(quote => quote.Id).FirstOrDefault()
                join quote in context.PriceQuotes.AsNoTracking() on winningId equals quote.Id
                select quote).ToListAsync(ct);
    }

    public Task<List<PriceQuote>> ReadBoundaryMarketQuotes(long[] ids, DateTime start, DateTime end, CancellationToken ct)
    {
        var listings = context.AssetListings.Where(listing => ids.Contains(listing.Id));
        var market = context.PriceQuotes.AsNoTracking().OnlyAutomatic().Where(quote => quote.Price > 0);
        var before = from listing in listings
                     let time = market.Where(quote => quote.AssetListingId == listing.Id && quote.PriceTime < start)
                         .OrderByDescending(quote => quote.PriceTime).Select(quote => (DateTimeOffset?)quote.PriceTime).FirstOrDefault()
                     join quote in market on new { ListingId = listing.Id, Time = time }
                         equals new { ListingId = quote.AssetListingId, Time = (DateTimeOffset?)quote.PriceTime }
                     select quote;
        var after = from listing in listings
                    let time = market.Where(quote => quote.AssetListingId == listing.Id && quote.PriceTime >= end)
                        .OrderBy(quote => quote.PriceTime).Select(quote => (DateTimeOffset?)quote.PriceTime).FirstOrDefault()
                    join quote in market on new { ListingId = listing.Id, Time = time }
                        equals new { ListingId = quote.AssetListingId, Time = (DateTimeOffset?)quote.PriceTime }
                    select quote;
        return before.Concat(after).ToListAsync(ct);
    }

    public async Task<HashSet<ExchangePriceClosure>> ReadExchangeMarketDays(string[] exchanges, DateTime start, DateTime end, CancellationToken ct)
    {
        var days = await context.PriceQuotes.AsNoTracking().OnlyAutomatic()
            .Where(quote => quote.AssetListing.ExchangeMic != null && exchanges.Contains(quote.AssetListing.ExchangeMic)
                && quote.PriceTime >= start && quote.PriceTime < end && quote.Price > 0)
            .Select(quote => new { Mic = quote.AssetListing.ExchangeMic!, Day = quote.PriceTime.Date })
            .Distinct().ToListAsync(ct);
        return days.Select(day => new ExchangePriceClosure(day.Mic, DateOnly.FromDateTime(day.Day))).ToHashSet();
    }

    public Task<List<ExchangePriceClosure>> ReadClosures(DateOnly start, DateOnly end, CancellationToken ct) =>
        context.ExchangePriceClosures.AsNoTracking().Where(row => row.Day >= start && row.Day < end).ToListAsync(ct);

    public Task<List<AcceptedPriceDay>> ReadAcceptedDays(DateOnly start, DateOnly end, CancellationToken ct) =>
        context.AcceptedPriceDays.AsNoTracking().Where(row => row.Day >= start && row.Day < end).ToListAsync(ct);

    public Task<string?> SaveDecisions(DateOnly start, DateOnly end, MissingPriceDecisions decisions, CancellationToken ct) =>
        context.InOneStepAsync<string?>(async () =>
        {
            if (decisions.Apply)
            {
                var error = await ValidateTargets(start, end, decisions, ct);
                if (error is not null) return error;
            }

            var closures = decisions.Closures.ToHashSet();
            var accepted = decisions.AcceptedDays.ToHashSet();
            var existingClosures = await context.ExchangePriceClosures
                .Where(row => row.Day >= start && row.Day < end).ToListAsync(ct);
            var existingAccepted = await context.AcceptedPriceDays
                .Where(row => row.Day >= start && row.Day < end).ToListAsync(ct);

            if (decisions.Apply)
            {
                context.ExchangePriceClosures.AddRange(closures.Except(existingClosures));
                context.AcceptedPriceDays.AddRange(accepted.Except(existingAccepted));
            }
            else
            {
                context.ExchangePriceClosures.RemoveRange(existingClosures.Where(closures.Contains));
                context.AcceptedPriceDays.RemoveRange(existingAccepted.Where(accepted.Contains));
            }

            await context.SaveChangesAsync(ct);
            return null;
        }, ct);

    private async Task<string?> ValidateTargets(DateOnly start, DateOnly end, MissingPriceDecisions decisions, CancellationToken ct)
    {
        if (decisions.Closures.Count > 0)
        {
            var exchanges = decisions.Closures.Select(row => row.ExchangeMic).Distinct().ToArray();
            var known = await context.AssetListings.Where(row => row.ExchangeMic != null && exchanges.Contains(row.ExchangeMic))
                .Select(row => row.ExchangeMic!).ToListAsync(ct);
            if (exchanges.Except(known).FirstOrDefault() is string unknown)
                return $"Unknown exchange {unknown}.";
        }

        if (decisions.AcceptedDays.Count == 0) return null;
        var ids = decisions.AcceptedDays.Select(row => row.ListingId).Distinct().ToArray();
        var existing = await context.AssetListings.Where(row => ids.Contains(row.Id)).Select(row => row.Id).ToListAsync(ct);
        if (ids.Except(existing).FirstOrDefault() is > 0 and var unknownId)
            return $"Unknown listing {unknownId}.";

        var from = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var until = end.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var prices = (await ReadPriorQuotes(ids, from, ct)).Concat(await ReadQuotes(ids, from, until, ct))
            .GroupBy(quote => quote.AssetListingId)
            .ToDictionary(group => group.Key, group => DateOnly.FromDateTime(group.Min(quote => quote.PriceTime).UtcDateTime));
        foreach (var row in decisions.AcceptedDays)
        {
            if (!prices.TryGetValue(row.ListingId, out var first) || first >= row.Day)
                return $"Listing {row.ListingId} has no earlier price for {row.Day:yyyy-MM-dd}.";
        }

        return null;
    }
}