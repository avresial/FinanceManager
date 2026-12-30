using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Domain.Assets.Services;

/// <summary>
/// Reads prices for an <see cref="Entities.AssetListing"/> with automatic provider fallback:
/// serves cached <see cref="Entities.PriceQuote"/> rows first, fetches from the listing's
/// configured <see cref="Entities.MarketDataSymbol"/> when data is missing, normalises the raw
/// quote with <see cref="Entities.AssetListing.PriceMultiplier"/> (e.g. GBX → GBP) and converts
/// to the requested currency. Keyed on the listing rather than a globally-unique ticker, so the
/// same instrument trading on several exchanges is priced independently.
/// </summary>
public interface IInvestmentPriceProvider
{
    /// <summary>
    /// Resolves a price while preserving a safe retry message when today's UTC exchange rate has
    /// not been published yet.
    /// </summary>
    Task<InvestmentPriceResult> GetPricePerUnitResultAsync(
        long assetListingId,
        Currency targetCurrency,
        DateTime asOf,
        CancellationToken ct = default);

    /// <summary>
    /// Get the normalised price per unit for <paramref name="assetListingId"/> converted to
    /// <paramref name="targetCurrency"/> as of <paramref name="asOf"/>. Uses the most recent quote
    /// on or before that date, fetching from the provider when the cache has nothing. A weekend
    /// <paramref name="asOf"/> is priced from that week's Friday close — exchanges are shut, so no
    /// provider publishes a Saturday or Sunday value. Returns 0 when no price can be determined.
    /// </summary>
    Task<decimal> GetPricePerUnitAsync(long assetListingId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// <see cref="GetPricePerUnitAsync"/> for many listings and days, reading the stored quotes in one query. It never
    /// fetches from a provider and leaves out every request without a stored quote; ask
    /// <see cref="GetPricePerUnitAsync"/> for those. It stops at the first stored quote that cannot be converted, so the
    /// later requests are left out too. Keys are the requested listing and calendar day.
    /// </summary>
    Task<IReadOnlyDictionary<(long ListingId, DateTime Date), decimal>> GetStoredPricesPerUnitAsync(
        IReadOnlyCollection<(long ListingId, DateTime Date)> requests,
        Currency targetCurrency,
        CancellationToken ct = default);

    /// <summary>Cached target prices or stored quotes already in the requested currency. Never fetches quotes or rates.</summary>
    Task<IReadOnlyDictionary<(long ListingId, DateTime Date), decimal>> GetStoredPricesInTargetCurrencyAsync(
        IReadOnlyCollection<(long ListingId, DateTime Date)> requests,
        Currency targetCurrency,
        CancellationToken ct = default);

    /// <summary>Price in the requested currency only. Returns zero if the quote or its exchange rate is unavailable.</summary>
    Task<decimal> GetPriceInTargetCurrencyAsync(long assetListingId, Currency targetCurrency, DateTime asOf, CancellationToken ct = default);

    /// <summary>Prices listings in order, allowing USD fallback only when requested.</summary>
    Task<IReadOnlyDictionary<long, decimal>> GetPricesPerUnitAsync(
        IReadOnlyList<long> listingIds, Currency targetCurrency, DateTime asOf, bool allowUsdFallback, CancellationToken ct = default) =>
        ReadByListingAsync(listingIds, id => allowUsdFallback
            ? GetPricePerUnitAsync(id, targetCurrency, asOf, ct)
            : GetPriceInTargetCurrencyAsync(id, targetCurrency, asOf, ct), ct);

    /// <summary>
    /// Get the per-day price per unit for <paramref name="assetListingId"/> converted to
    /// <paramref name="targetCurrency"/> over [<paramref name="start"/>, <paramref name="end"/>].
    /// Days without a quote — weekends included — carry the latest known older price forward, so a
    /// Saturday and Sunday both report that week's Friday close.
    /// </summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetPricePerUnitSeriesAsync(
        long assetListingId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default);

    /// <summary>Latest available quote for each day, carried forward in its stored currency without FX fallback.</summary>
    Task<IReadOnlyDictionary<DateTime, PriceQuote>> GetNativePriceSeriesAsync(
        long assetListingId, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>Reads native quote histories for several listings, preserving the single-listing pricing rules.</summary>
    Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>>> GetNativePriceSeriesAsync(
        IReadOnlyList<long> listingIds, DateTime start, DateTime end, CancellationToken ct = default) =>
        ReadByListingAsync(listingIds, id => GetNativePriceSeriesAsync(id, start, end, ct), ct);

    /// <summary>Reads converted histories for several listings, preserving the single-listing pricing rules.</summary>
    Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetPricePerUnitSeriesAsync(
        IReadOnlyList<long> listingIds, Currency targetCurrency, DateTime start, DateTime end, CancellationToken ct = default) =>
        ReadByListingAsync(listingIds, id => GetPricePerUnitSeriesAsync(id, targetCurrency, start, end, ct), ct);

    private static async Task<IReadOnlyDictionary<long, T>> ReadByListingAsync<T>(
        IReadOnlyList<long> listingIds, Func<long, Task<T>> read, CancellationToken ct)
    {
        Dictionary<long, T> results = [];
        foreach (var id in listingIds)
        {
            ct.ThrowIfCancellationRequested();
            results[id] = await read(id);
        }
        return results;
    }

    /// <summary>
    /// Ensure stored end-of-day quotes exist for <paramref name="assetListingId"/> over
    /// [<paramref name="start"/>, <paramref name="end"/>], fetching from the provider chain and
    /// persisting when coverage is missing. Performs no currency conversion. Only trading days are
    /// requested from the provider; a range holding no trading day at all is answered from the last
    /// close before it. Returns <c>true</c> when at least one quote covers the range after the attempt.
    /// </summary>
    Task<bool> EnsureQuotesAsync(long assetListingId, DateTime start, DateTime end, CancellationToken ct = default);
}