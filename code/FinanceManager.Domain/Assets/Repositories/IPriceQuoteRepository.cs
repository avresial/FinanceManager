using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Repositories;

public interface IPriceQuoteRepository
{
    /// <summary>Get a price quote by its database id, or <c>null</c> if none exists.</summary>
    Task<PriceQuote?> Get(long id, CancellationToken cancellationToken = default);

    /// <summary>The most recent quote on or before <paramref name="asOf"/> for a listing, the manual one if its day has several, optionally restricted to a provider.</summary>
    Task<PriceQuote?> GetLatestOnOrBefore(long assetListingId, DateTimeOffset asOf, MarketDataProvider? provider = null, CancellationToken cancellationToken = default);

    /// <summary>All quotes for a listing whose <see cref="PriceQuote.PriceTime"/> falls within [start, end].</summary>
    Task<IReadOnlyList<PriceQuote>> GetRange(long assetListingId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);

    /// <summary>
    /// The quotes of several listings within [start, end] in one query, the latest day first and the manual price first
    /// within a day, as <see cref="GetLatestOnOrBefore"/> orders them.
    /// </summary>
    Task<IReadOnlyList<PriceQuote>> GetRangeBestFirst(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);

    /// <summary>First usable quote date per listing, to distinguish unquoted holdings from unavailable FX.</summary>
    Task<IReadOnlyDictionary<long, DateTimeOffset>> GetFirstQuoteTimes(IReadOnlyCollection<long> listingIds, CancellationToken ct = default);

    /// <summary>Insert a new price quote and return the persisted entity (with its generated id).</summary>
    Task<PriceQuote> Add(PriceQuote quote, CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert the quotes, or update the existing ones matched by (AssetListingId, Provider, PriceTime, QuoteType), in a single
    /// transaction, loading existing rows once and calling SaveChangesAsync once.
    /// </summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">Another change saved one of the quotes at the same moment. Nothing was saved.</exception>
    Task<IReadOnlyList<PriceQuote>> UpsertRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default);

    /// <summary>Delete the manual price of a listing on a day and keep its market prices. Returns <c>false</c> when there is none.</summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">The delete collided with another change.</exception>
    Task<bool> DeleteManual(long assetListingId, DateOnly day, CancellationToken cancellationToken = default);

    /// <summary>Delete the quote with the given id. Returns <c>false</c> when no such quote exists.</summary>
    Task<bool> Delete(long id, CancellationToken cancellationToken = default);
}