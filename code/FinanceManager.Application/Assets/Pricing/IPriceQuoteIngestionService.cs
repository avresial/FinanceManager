using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Application.Assets.Pricing;

public interface IPriceQuoteIngestionService
{
    /// <summary>
    /// Fetches end-of-day quotes for <paramref name="listing"/> over the window from its enabled
    /// market-data symbols (first source that returns data wins) and stores them. When both ends of the window are
    /// covered, it sends at most one request for the days missing in between (<see cref="PriceGaps"/>).
    /// Does nothing when no price is missing or the window contains no trading day.
    /// </summary>
    Task FetchAndStoreAsync(AssetListing listing, DateTime start, DateTime end, CancellationToken ct = default);
}