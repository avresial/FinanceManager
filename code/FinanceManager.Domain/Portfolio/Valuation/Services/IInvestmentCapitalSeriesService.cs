using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;

namespace FinanceManager.Domain.Portfolio.Valuation.Services;

public interface IInvestmentCapitalSeriesService
{
    /// <summary>Remaining purchase cost by listing and day, omitting dates whose open cost cannot be converted.</summary>
    Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetListingCapitalSeriesAsync(
        int userId, Currency targetCurrency, DateTime start, DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct);

    /// <summary>
    /// Same as the overload above, from capital-flow inputs the caller already read up to <paramref name="end"/>, so one read can
    /// serve several target currencies. Inputs traded after <paramref name="end"/> are ignored.
    /// With <paramref name="strict"/>, a listing has no cost while it holds units bought without a recorded price, and a purchase is never
    /// converted at a rate published after it: the last rate of the week before stands in, or else the rate of the day shown.
    /// </summary>
    Task<IReadOnlyDictionary<long, IReadOnlyDictionary<DateTime, decimal>>> GetListingCapitalSeriesAsync(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, Currency targetCurrency, DateTime start,
        DateTime end, IReadOnlySet<long> listingIds, CancellationToken ct, bool strict = false);

    /// <summary>
    /// Remaining weighted-average cost basis of the owner's pooled holdings (one cost pool per listing across every trade of
    /// <paramref name="userId"/>, linked to an account or not) over [<paramref name="start"/>,
    /// <paramref name="end"/>]. Buy rows add their purchase cost and fee; Sell rows remove only the
    /// historical cost of the quantity sold, never the sale proceeds. Activity before the range is
    /// replayed into the first visible point, so a sale price or a historical edit cannot create an
    /// unrelated capital jump. The current investment model has no standalone deposit, withdrawal,
    /// or transfer rows; unsupported future transaction types are ignored.
    /// </summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetCapitalSeriesAsync(
        int userId,
        Currency targetCurrency,
        DateTime start,
        DateTime end,
        CancellationToken ct = default);

    /// <summary>Same as the overload above, for the given listings only.</summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetCapitalSeriesAsync(int userId, Currency targetCurrency, DateTime start, DateTime end,
        IReadOnlySet<long> listingIds, CancellationToken ct);

    /// <summary>
    /// The pooled capital series of the given inputs, in which every purchase cost has grown with <paramref name="levels"/> since its trade
    /// date. With an unchanged level it equals the capital series. <paramref name="levels"/> holds a positive level for every purchase date
    /// and for every day in the range from the first purchase on.
    /// </summary>
    Task<IReadOnlyDictionary<DateTime, decimal>> GetIndexedCapitalSeriesAsync(
        IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput> capitalInputs, Currency targetCurrency, DateTime start,
        DateTime end, IReadOnlyDictionary<DateTime, decimal> levels, CancellationToken ct);
}