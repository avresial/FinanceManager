using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;

namespace FinanceManager.Domain.Portfolio.Valuation.Services;

public interface IInvestmentBenchmarkService
{
    /// <summary>
    /// What the money in the capital series (<see cref="IInvestmentCapitalSeriesService"/>) would be worth in the benchmark, in
    /// <paramref name="targetCurrency"/> for every day in [<paramref name="start"/>, <paramref name="end"/>].
    /// A null <paramref name="assetListingId"/> selects the default Polish inflation index.
    /// </summary>
    /// <remarks>
    /// Each purchase adds its cost on its trade date and grows with the benchmark from that day. A sale removes the same share of
    /// the holding's benchmark position as of its capital. The history is always replayed from the first purchase, so a day has the
    /// same value in every range. Without benchmark levels back to that purchase there are no values, only the reason.
    /// </remarks>
    Task<InvestmentBenchmarkSeries> GetBenchmarkSeriesAsync(
        long? assetListingId,
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default);

    /// <summary>Same as the overload above, counting only the trades in the given listings.</summary>
    Task<InvestmentBenchmarkSeries> GetBenchmarkSeriesAsync(long? assetListingId, int userId, Currency targetCurrency,
        DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct);
}