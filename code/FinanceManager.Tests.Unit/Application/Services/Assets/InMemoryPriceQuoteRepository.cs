using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

/// <summary>Minimal in-memory <see cref="IPriceQuoteRepository"/> so fetch→store→read flows are exercised end-to-end.</summary>
internal sealed class InMemoryPriceQuoteRepository : IPriceQuoteRepository
{
    private readonly List<PriceQuote> _quotes = [];
    private long _nextId = 1;

    public IReadOnlyList<PriceQuote> All => _quotes;
    public int BulkUpsertCalls { get; private set; }

    public Task<IReadOnlyDictionary<long, DateTimeOffset>> GetFirstQuoteTimes(IReadOnlyCollection<long> listingIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<long, DateTimeOffset>>(_quotes.Where(q => listingIds.Contains(q.AssetListingId) && q.Price > 0m)
            .GroupBy(q => q.AssetListingId).ToDictionary(g => g.Key, g => g.Min(q => q.PriceTime)));

    public void Seed(PriceQuote quote) => _quotes.Add(quote);

    public Task<PriceQuote?> Get(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_quotes.FirstOrDefault(x => x.Id == id));

    public Task<PriceQuote?> GetLatestOnOrBefore(long assetListingId, DateTimeOffset asOf, MarketDataProvider? provider = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(_quotes
            .Where(x => x.AssetListingId == assetListingId && x.PriceTime <= asOf && (provider is null || x.Provider == provider))
            .OrderByDescending(x => x.PriceTime)
            .FirstOrDefault());

    public Task<IReadOnlyList<PriceQuote>> GetRange(long assetListingId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PriceQuote>>(_quotes
            .Where(x => x.AssetListingId == assetListingId && x.PriceTime >= start && x.PriceTime <= end)
            .OrderBy(x => x.PriceTime)
            .ToList());

    public Task<PriceQuote> Add(PriceQuote quote, CancellationToken cancellationToken = default)
    {
        quote.Id = _nextId++;
        _quotes.Add(quote);
        return Task.FromResult(quote);
    }

    public Task<PriceQuote> Upsert(PriceQuote quote, CancellationToken cancellationToken = default)
    {
        var existing = _quotes.FirstOrDefault(x =>
            x.AssetListingId == quote.AssetListingId
            && x.Provider == quote.Provider
            && x.PriceTime == quote.PriceTime
            && x.QuoteType == quote.QuoteType);

        if (existing is not null)
        {
            existing.Price = quote.Price;
            existing.Currency = quote.Currency;
            existing.RawPrice = quote.RawPrice;
            existing.RawCurrency = quote.RawCurrency;
            existing.MarketDataSymbolId = quote.MarketDataSymbolId;
            existing.FetchedAt = quote.FetchedAt;
            return Task.FromResult(existing);
        }

        return Add(quote, cancellationToken);
    }

    public Task<IReadOnlyList<PriceQuote>> UpsertRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default)
    {
        if (quotes.Count == 0) return Task.FromResult<IReadOnlyList<PriceQuote>>([]);

        BulkUpsertCalls++;
        var result = new List<PriceQuote>(quotes.Count);
        foreach (var quote in quotes)
        {
            var existing = _quotes.FirstOrDefault(x =>
                x.AssetListingId == quote.AssetListingId
                && x.Provider == quote.Provider
                && x.PriceTime == quote.PriceTime
                && x.QuoteType == quote.QuoteType);

            if (existing is not null)
            {
                existing.Price = quote.Price;
                existing.Currency = quote.Currency;
                existing.RawPrice = quote.RawPrice;
                existing.RawCurrency = quote.RawCurrency;
                existing.MarketDataSymbolId = quote.MarketDataSymbolId;
                existing.FetchedAt = quote.FetchedAt;
                result.Add(existing);
            }
            else
            {
                quote.Id = _nextId++;
                _quotes.Add(quote);
                result.Add(quote);
            }
        }

        return Task.FromResult<IReadOnlyList<PriceQuote>>(result);
    }

    public Task<bool> Delete(long id, CancellationToken cancellationToken = default)
    {
        var removed = _quotes.RemoveAll(x => x.Id == id);
        return Task.FromResult(removed > 0);
    }
}