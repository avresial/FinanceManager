using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Repositories;

public interface IMissingPriceRepository
{
    Task<IReadOnlyDictionary<long, uint>> ReadHeldDays(DateTime start, DateTime end, CancellationToken ct);
    Task<List<AssetListing>> ReadListings(long[] ids, CancellationToken ct);
    Task<List<PriceQuote>> ReadQuotes(long[] ids, DateTime start, DateTime end, CancellationToken ct);
    Task<List<PriceQuote>> ReadPriorQuotes(long[] ids, DateTime start, CancellationToken ct);
    Task<List<PriceQuote>> ReadBoundaryMarketQuotes(long[] ids, DateTime start, DateTime end, CancellationToken ct);
    Task<HashSet<ExchangePriceClosure>> ReadExchangeMarketDays(string[] exchanges, DateTime start, DateTime end, CancellationToken ct);
    Task<List<ExchangePriceClosure>> ReadClosures(DateOnly start, DateOnly end, CancellationToken ct);
    Task<List<AcceptedPriceDay>> ReadAcceptedDays(DateOnly start, DateOnly end, CancellationToken ct);

    /// <summary>Applies an atomic change. Returns a validation message if a decision has an unknown target or no prior quote.</summary>
    Task<string?> SaveDecisions(DateOnly start, DateOnly end, MissingPriceDecisions decisions, CancellationToken ct);
}