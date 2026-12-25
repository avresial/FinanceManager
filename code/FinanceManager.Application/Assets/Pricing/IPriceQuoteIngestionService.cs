using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Application.Assets.Pricing;

public interface IPriceQuoteIngestionService
{
    /// <summary>
    /// Fetches end-of-day quotes for <paramref name="listing"/> over the window from its enabled
    /// market-data symbols and stores them. Asks one source if the listing already has a price to show, otherwise one
    /// after another until it has. Does nothing when no source is worth asking or the window contains no trading day.
    /// </summary>
    Task FetchAndStoreAsync(AssetListing listing, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>
    /// True when <paramref name="existing"/>, the stored quotes of the window, lack a day that a source is worth
    /// asking for. Works on the given data only, so a covered window costs no query and no lock.
    /// </summary>
    Task<bool> NeedsFetchAsync(
        AssetListing listing, IReadOnlyList<PriceQuote> existing, DateTime start, DateTime end, CancellationToken ct = default);
}