using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Domain.Transactions.Shared.Repositories;

namespace FinanceManager.Domain.Transactions.Investments.Repositories;

public interface IInvestmentTransactionRepository
{
    /// <summary>One page of the owner's trades, newest first. Always read with labels and listing, so <c>IncludeDetails</c> is ignored.</summary>
    Task<IReadOnlyList<InvestmentTransaction>> GetHistoryByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// The summed cash impact (a sale's gross value less its fee, a purchase's gross value plus its fee, negated) and the trade count per trade
    /// currency of every trade <see cref="GetHistoryByUser"/> would list for the same range, currency and search filters, however many pages
    /// that is. <c>Take</c>, the boundary and <c>IncludeDetails</c> are ignored.
    /// </summary>
    Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotalsByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// The distinct UTC days with at least one trade <see cref="GetHistoryByUser"/> would list for the same filters, however many pages that is,
    /// in no particular order. <c>Take</c>, the boundary and <c>IncludeDetails</c> are ignored.
    /// </summary>
    Task<IReadOnlyList<DateOnly>> GetDaysByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// Top movers candidates: per currency, the <paramref name="take"/> largest inflows and the <paramref name="take"/> largest outflows by
    /// value among every entry <see cref="GetHistoryByUser"/> would list for the same filters, however many pages that is. The boundary, <c>Take</c> and
    /// <c>IncludeDetails</c> of the query are ignored. The amount and value are the cash impact in the trade currency; the title is the ticker, the detail Buy or Sell.
    /// Inflows are sales and outflows purchases. Trades with no unit price are left out: <see cref="GetRangeTotalsByUser"/> counts them.
    /// </summary>
    Task<IReadOnlyList<OwnerMover>> GetTopMoversByUser(long userId, OwnerHistoryQuery query, int take, CancellationToken ct = default);

    /// <summary>Distinct currency codes of the user's trades.</summary>
    Task<IReadOnlyList<string>> GetCurrenciesByUser(long userId, CancellationToken ct = default);

    /// <summary>Distinct names of the labels on the user's trades.</summary>
    Task<IReadOnlyList<string>> GetLabelNamesByUser(long userId, CancellationToken ct = default);

    /// <summary>Whether the user has at least one trade. Short-circuits in the database.</summary>
    Task<bool> HasAnyByUser(long userId, CancellationToken ct = default);

    /// <summary>Get a transaction by its database id, or <c>null</c> if none exists.</summary>
    Task<InvestmentTransaction?> Get(long id, CancellationToken cancellationToken = default);

    /// <summary>Get a user's transactions whose <see cref="InvestmentTransaction.TradeDate"/> falls within [startDate, endDate].</summary>
    Task<IReadOnlyList<InvestmentTransaction>> GetByUser(long userId, DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// The number of trades per user in one grouped query. Users without trades are omitted,
    /// so callers should treat a missing key as zero. Id 0 is never a user and is ignored.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>> GetCountPerUser(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default);

    /// <summary>Insert a new transaction and return the persisted entity (with its generated id).</summary>
    Task<InvestmentTransaction> Add(InvestmentTransaction transaction, CancellationToken cancellationToken = default);

    /// <summary>
    /// Insert new transactions together, all or none on a relational database. After a failure other than
    /// <see cref="TransactionBatchRejectedException"/> they may be stored. Save other staged changes first: they would be written by
    /// this call, and nothing stays tracked after it, whether it succeeds or fails.
    /// </summary>
    /// <exception cref="TransactionBatchRejectedException">The database refused the batch and saved nothing.</exception>
    Task Add(IReadOnlyCollection<InvestmentTransaction> transactions, CancellationToken cancellationToken = default);

    /// <summary>Update an existing transaction. Returns <c>false</c> when no transaction with that id exists.</summary>
    Task<bool> Update(InvestmentTransaction transaction, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a recovered unit price on the stored copy of <paramref name="readTrade"/>, and nothing else, only while that
    /// trade still has no price and still has the listing, currency and trade date the price was quoted for. Returns
    /// <c>false</c> when nothing was saved, for example because the trade was edited or priced after it was read.
    /// </summary>
    Task<bool> SetMissingUnitPrice(InvestmentTransaction readTrade, decimal unitPrice, CancellationToken cancellationToken = default);

    /// <summary>Delete the transaction with the given id. Returns <c>false</c> when no such transaction exists.</summary>
    Task<bool> Delete(long id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ListingTradePrice>> GetLatestPricesByUserAsOf(long userId, DateOnly asOf, IReadOnlyCollection<long> listingIds, CancellationToken ct);
    Task<IReadOnlyList<InvestmentTransaction>> GetLatestUnpricedTradesByUserAsOf(long userId, DateOnly asOf, IReadOnlyCollection<long> listingIds, CancellationToken ct);

    public sealed record ListingTradePrice(long AssetListingId, string Currency, decimal UnitPrice);

    /// <summary>
    /// Gets only the requested transactions of <paramref name="userId"/>, ordered by posting date then id.
    /// The owner predicate is applied before materialisation, so ids of other users are never returned.
    /// </summary>
    Task<IReadOnlyList<InvestmentTransaction>> GetByUserAndIds(
        long userId,
        IReadOnlyCollection<long> transactionIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bounded historical capital reconstruction inputs: every trade of <paramref name="userId"/> on or before <paramref name="toDate"/>,
    /// ordered by posting date then id. The projection includes the stable transaction/listing identity so
    /// the application can replay same-day history deterministically without loading entity graphs.
    /// </summary>
    Task<IReadOnlyList<UserCapitalFlowInput>> GetCapitalFlowInputsByUser(long userId, DateOnly toDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// The distinct <see cref="AssetListing"/> ids referenced by any investment transaction across all
    /// users, resolved in a single grouped query. Feeds maintenance jobs (e.g. the weekly price
    /// backfill) that must cover every instrument anyone holds without materialising transactions.
    /// </summary>
    Task<IReadOnlyList<long>> GetDistinctAssetListingIds(CancellationToken cancellationToken = default);

    /// <summary>
    /// Pages the trades of <paramref name="userId"/>, with the same ordering, cursor and filters plus an optional listing.
    /// </summary>
    Task<(IReadOnlyList<InvestmentTransaction> Items, bool HasMore)> GetHistoryPageByUser(
        long userId,
        int pageSize,
        DateOnly? cursorTradeDate = null,
        long? cursorId = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        long? assetListingId = null,
        InvestmentTransactionType? type = null,
        string? search = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Non-zero signed units per listing as of a date, pooled across all of the owner's trades regardless of price,
    /// summed in the database and ordered by listing id. Oversold positions stay negative.
    /// </summary>
    Task<IReadOnlyList<InvestmentHolding>> GetHoldingsByUserAsOf(long userId, DateOnly asOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opening holdings before <paramref name="startDate"/> and daily signed-quantity deltas within [<paramref name="startDate"/>,
    /// <paramref name="endDate"/>], pooled per listing across all of the owner's trades. Positions and days
    /// that net to zero are omitted.
    /// </summary>
    Task<UserValuationInputs> GetValuationInputsByUser(long userId, DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default);

    public sealed record UserValuationOpeningPosition(long AssetListingId, decimal Quantity);

    public sealed record UserValuationTradeInput(long AssetListingId, DateOnly TradeDate, decimal SignedQuantity);

    public sealed record UserValuationInputs(
        IReadOnlyList<UserValuationOpeningPosition> OpeningPositions,
        IReadOnlyList<UserValuationTradeInput> InWindowTrades)
    {
        /// <summary>The same inputs with only the given listings.</summary>
        public UserValuationInputs For(IReadOnlySet<long> listingIds) => new(
            [.. OpeningPositions.Where(position => listingIds.Contains(position.AssetListingId))],
            [.. InWindowTrades.Where(trade => listingIds.Contains(trade.AssetListingId))]);
    }

    public sealed record UserCapitalFlowInput(
        long TransactionId,
        long AssetListingId,
        DateOnly TradeDate,
        InvestmentTransactionType Type,
        decimal Quantity,
        decimal UnitPrice,
        decimal? Fee,
        string Currency);
}