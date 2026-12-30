using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Repositories;

public interface IPriceQuoteRepository
{
    /// <summary>Get a price quote by its database id, or <c>null</c> if none exists.</summary>
    Task<PriceQuote?> Get(long id, CancellationToken cancellationToken = default);

    /// <summary>The most recent quote on or before <paramref name="asOf"/> for a listing, using daily quote precedence, optionally restricted to a provider.</summary>
    Task<PriceQuote?> GetLatestOnOrBefore(long assetListingId, DateTimeOffset asOf, MarketDataProvider? provider = null, CancellationToken cancellationToken = default);

    /// <summary>The same latest quote for each requested listing, omitting listings without a quote.</summary>
    Task<IReadOnlyDictionary<long, PriceQuote>> GetLatestOnOrBefore(IReadOnlyCollection<long> listingIds, DateTimeOffset asOf, CancellationToken cancellationToken = default);

    /// <summary>All quotes for a listing whose <see cref="PriceQuote.PriceTime"/> falls within [start, end].</summary>
    Task<IReadOnlyList<PriceQuote>> GetRange(long assetListingId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);

    /// <summary>
    /// The quotes of several listings within [start, end] in one query, ordered so that for each listing the first quote
    /// on or before a time is the one <see cref="GetLatestOnOrBefore"/> returns for it.
    /// </summary>
    Task<IReadOnlyList<PriceQuote>> GetRangeBestFirst(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);

    /// <summary>The same batch range with the source navigation loaded for daily quote precedence.</summary>
    Task<IReadOnlyList<PriceQuote>> GetRangeBestFirstWithSources(IReadOnlyCollection<long> listingIds, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);

    /// <summary>First usable quote date per listing, to distinguish unquoted holdings from unavailable FX.</summary>
    Task<IReadOnlyDictionary<long, DateTimeOffset>> GetFirstQuoteTimes(IReadOnlyCollection<long> listingIds, CancellationToken ct = default);

    /// <summary>Insert a new price quote without a source link and return the persisted entity (with its generated id).</summary>
    Task<PriceQuote> Add(PriceQuote quote, CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert or update quotes without a source link, such as manual prices, matched by listing, provider, time and type.
    /// Quotes from a source are saved with <see cref="UpsertFetched"/>.
    /// </summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">Another change saved one of the quotes at the same moment. Nothing was saved.</exception>
    Task<IReadOnlyList<PriceQuote>> UpsertRange(IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert or update the quotes fetched from <paramref name="source"/>, matched by listing, provider, time, type and source.
    /// Returns an empty list and saves nothing when, at the time of the save, that source is switched off, replaced or has another
    /// symbol. A source that was switched off and on again in the meantime is current. The check and the save are one step.
    /// </summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">Another change saved one of the quotes at the same moment. Nothing was saved.</exception>
    Task<IReadOnlyList<PriceQuote>> UpsertFetched(MarketDataSymbol source, IReadOnlyList<PriceQuote> quotes, CancellationToken cancellationToken = default);

    /// <summary>Delete the manual price of a listing on a day and keep its market prices. Returns <c>false</c> when there is none.</summary>
    /// <exception cref="Exceptions.AssetChangeRefusedException">The delete collided with another change.</exception>
    Task<bool> DeleteManual(long assetListingId, DateOnly day, CancellationToken cancellationToken = default);

    /// <summary>Delete the quote with the given id. Returns <c>false</c> when no such quote exists.</summary>
    Task<bool> Delete(long id, CancellationToken cancellationToken = default);
}