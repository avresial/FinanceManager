using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Repositories;

public interface IMarketDataSymbolRepository
{
    /// <summary>Get a market-data symbol by its database id, or <c>null</c> if none exists.</summary>
    Task<MarketDataSymbol?> Get(long id, CancellationToken cancellationToken = default);

    /// <summary>Get all provider symbols mapped to the given listing.</summary>
    Task<IReadOnlyList<MarketDataSymbol>> GetByListing(long assetListingId, CancellationToken cancellationToken = default);

    /// <summary>Get the globally unique provider symbol mapping, or <c>null</c>.</summary>
    Task<MarketDataSymbol?> Get(MarketDataProvider provider, string symbol, CancellationToken cancellationToken = default);

    /// <summary>Insert a new provider symbol and return the persisted entity (with its generated id).</summary>
    Task<MarketDataSymbol> Add(MarketDataSymbol symbol, CancellationToken cancellationToken = default);

    /// <summary>Insert the symbol, or update the existing one matched by (Provider, Symbol).</summary>
    Task<MarketDataSymbol> Upsert(MarketDataSymbol symbol, CancellationToken cancellationToken = default);

    /// <summary>Update an existing symbol's editable fields by id (AssetListingId and CreatedAt untouched). Returns <c>false</c> when none exists.</summary>
    Task<bool> Update(MarketDataSymbol symbol, CancellationToken cancellationToken = default);

    /// <summary>
    /// Record the outcome of a price fetch (success timestamp and/or last error) for diagnostics.
    /// <paramref name="pricesAskedFrom"/> is the first day of a successful request that ran through today, or
    /// <c>null</c> to keep what is remembered. Returns <c>false</c> when no symbol with the given id exists.
    /// </summary>
    Task<bool> RecordFetchResult(long id, DateTimeOffset? lastSuccessfulPriceFetchAt, string? lastError, DateOnly? pricesAskedFrom, CancellationToken cancellationToken = default);

    /// <summary>
    /// Save a validated replacement source and disable the source it replaces in one atomic write. The replaced
    /// row is never deleted, so its quote history stays linked. A replacement with the replaced id only updates it.
    /// Throws <see cref="KeyNotFoundException"/> when the replaced symbol is not on the replacement's listing.
    /// </summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">The replacement collided with another change.</exception>
    Task<MarketDataSymbol> SaveReplacement(MarketDataSymbol replacement, long replacedSymbolId, CancellationToken cancellationToken = default);

    /// <summary>Delete the symbol with the given id. Returns <c>false</c> when no such symbol exists.</summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">The delete collided with another change.</exception>
    Task<bool> Delete(long id, CancellationToken cancellationToken = default);
}