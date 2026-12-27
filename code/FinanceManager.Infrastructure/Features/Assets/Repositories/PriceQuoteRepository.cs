using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace FinanceManager.Infrastructure.Features.Assets.Repositories;

public class PriceQuoteRepository(AppDbContext context) : IPriceQuoteRepository
{
    public Task<PriceQuote?> Get(long id, CancellationToken cancellationToken = default) =>
        context.PriceQuotes.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public Task<PriceQuote?> GetLatestOnOrBefore(long assetListingId, DateTimeOffset asOf, MarketDataProvider? provider = null, CancellationToken cancellationToken = default)
    {
        var query = context.PriceQuotes.AsNoTracking()
            .Where(x => x.AssetListingId == assetListingId && x.PriceTime <= asOf);

        if (provider is MarketDataProvider p)
            query = query.Where(x => x.Provider == p);

        return query.BestFirst().FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<long, PriceQuote>> GetLatestOnOrBefore(
        IReadOnlyCollection<long> listingIds, DateTimeOffset asOf, CancellationToken cancellationToken = default)
    {
        var quotes = context.PriceQuotes.AsNoTracking();
        var bestFirst = quotes.Where(quote => quote.PriceTime <= asOf).BestFirst();
        // A correlated top-one lookup uses the listing/date index without loading every older price.
        var latestIds = context.AssetListings.Where(listing => listingIds.Contains(listing.Id))
            .Select(listing => bestFirst.Where(quote => quote.AssetListingId == listing.Id)
                .Select(quote => (long?)quote.Id).FirstOrDefault());
        return await quotes.Where(quote => latestIds.Contains(quote.Id))
            .ToDictionaryAsync(quote => quote.AssetListingId, cancellationToken);
    }

    public async Task<IReadOnlyList<PriceQuote>> GetRange(long assetListingId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        await context.PriceQuotes.AsNoTracking()
            .Include(x => x.MarketDataSymbol)
            .Where(x => x.AssetListingId == assetListingId && x.PriceTime >= start && x.PriceTime <= end)
            .OrderBy(x => x.PriceTime)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PriceQuote>> GetRangeBestFirst(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        await RangeBestFirst(listingIds, start, end).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PriceQuote>> GetRangeBestFirstWithSources(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        await RangeBestFirst(listingIds, start, end).Include(x => x.MarketDataSymbol).ToListAsync(cancellationToken);

    private IQueryable<PriceQuote> RangeBestFirst(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end) =>
        context.PriceQuotes.AsNoTracking()
            .Where(x => listingIds.Contains(x.AssetListingId) && x.PriceTime >= start && x.PriceTime <= end)
            .BestFirst();

    public async Task<IReadOnlyDictionary<long, DateTimeOffset>> GetFirstQuoteTimes(IReadOnlyCollection<long> listingIds, CancellationToken ct = default) =>
        await context.PriceQuotes.Where(q => listingIds.Contains(q.AssetListingId) && q.Price > 0m)
            .GroupBy(q => q.AssetListingId)
            .Select(g => new { ListingId = g.Key, FirstQuote = g.Min(q => q.PriceTime) })
            .ToDictionaryAsync(q => q.ListingId, q => q.FirstQuote, ct);

    public async Task<PriceQuote> Add(PriceQuote quote, CancellationToken cancellationToken = default)
    {
        RefuseLinked([quote]);
        if (quote.FetchedAt == default) quote.FetchedAt = DateTimeOffset.UtcNow;

        context.PriceQuotes.Add(quote);
        await context.SaveChangesAsync(cancellationToken);
        return quote;
    }

    public async Task<IReadOnlyList<PriceQuote>> UpsertRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default)
    {
        RefuseLinked(quotes);
        return await SaveRange(quotes, cancellationToken);
    }

    public Task<IReadOnlyList<PriceQuote>> UpsertFetched(MarketDataSymbol source, IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default)
    {
        if (quotes.Any(q => q.MarketDataSymbolId != source.Id || q.AssetListingId != source.AssetListingId || q.Provider != source.Provider))
            throw new ArgumentException("Every quote must be linked to the source it was fetched from.", nameof(quotes));

        return context.InOneStepAsync(async () => await LockCurrentSource(source, cancellationToken)
            ? await SaveRange(quotes, cancellationToken)
            : [], cancellationToken, IsolationLevel.ReadCommitted);
    }

    // A source can be replaced while its prices are fetched, so linked quotes are only saved together with that check.
    private static void RefuseLinked(IReadOnlyList<PriceQuote> quotes)
    {
        if (quotes.Any(q => q.MarketDataSymbolId is not null))
            throw new ArgumentException($"Save quotes that are linked to a source with {nameof(UpsertFetched)}.", nameof(quotes));
    }

    private async Task<bool> LockCurrentSource(MarketDataSymbol source, CancellationToken cancellationToken)
    {
        // The row can also have been given another symbol since the fetch started.
        var current = context.MarketDataSymbols.Where(x => x.Id == source.Id && x.AssetListingId == source.AssetListingId
            && x.Provider == source.Provider && x.Symbol == source.Symbol && x.IsEnabled);

        if (!context.Database.IsRelational())
            return await current.AnyAsync(cancellationToken);

        // A write lock orders the save and replacement even on PostgreSQL, where a serializable read
        // alone can see the source as enabled while a replacement commits.
        return await current.ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsEnabled, x => x.IsEnabled), cancellationToken) != 0;
    }

    private async Task<IReadOnlyList<PriceQuote>> SaveRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken)
    {
        if (quotes.Count == 0) return [];

        var listingIds = quotes.Select(q => q.AssetListingId).Distinct().ToList();
        var providers = quotes.Select(q => q.Provider).Distinct().ToList();
        var quoteTypes = quotes.Select(q => q.QuoteType).Distinct().ToList();
        var minPriceTime = quotes.Min(q => q.PriceTime);
        var maxPriceTime = quotes.Max(q => q.PriceTime);

        var existing = await context.PriceQuotes
            .Where(x => listingIds.Contains(x.AssetListingId)
                && providers.Contains(x.Provider)
                && quoteTypes.Contains(x.QuoteType)
                && x.PriceTime >= minPriceTime
                && x.PriceTime <= maxPriceTime)
            .ToListAsync(cancellationToken);

        var existingByKey = existing.ToDictionary(
            x => (x.AssetListingId, x.Provider, x.PriceTime, x.QuoteType, x.MarketDataSymbolId));

        var result = new List<PriceQuote>(quotes.Count);
        foreach (var quote in quotes)
        {
            var key = (quote.AssetListingId, quote.Provider, quote.PriceTime, quote.QuoteType, quote.MarketDataSymbolId);
            if (existingByKey.TryGetValue(key, out var existingQuote))
            {
                existingQuote.Price = quote.Price;
                existingQuote.Currency = quote.Currency;
                existingQuote.RawPrice = quote.RawPrice;
                existingQuote.RawCurrency = quote.RawCurrency;
                existingQuote.FetchedAt = quote.FetchedAt == default ? DateTimeOffset.UtcNow : quote.FetchedAt;
                result.Add(existingQuote);
            }
            else
            {
                if (quote.FetchedAt == default) quote.FetchedAt = DateTimeOffset.UtcNow;
                context.PriceQuotes.Add(quote);
                result.Add(quote);
            }
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception.IsWriteConflict() || exception.IsDuplicateKey())
        {
            context.ChangeTracker.Clear();
            throw new AssetChangeRefusedException(exception);
        }

        return result;
    }

    public Task<bool> DeleteManual(long assetListingId, DateOnly day, CancellationToken cancellationToken = default) => context.InOneStepAsync(async () =>
    {
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var quotes = await context.PriceQuotes.OnlyManual()
            .Where(x => x.AssetListingId == assetListingId && x.PriceTime == start)
            .ToListAsync(cancellationToken);
        if (quotes.Count == 0) return false;

        context.PriceQuotes.RemoveRange(quotes);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }, cancellationToken);

    public async Task<bool> Delete(long id, CancellationToken cancellationToken = default)
    {
        var entity = await context.PriceQuotes.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null) return false;

        context.PriceQuotes.Remove(entity);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }
}