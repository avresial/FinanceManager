using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Portfolio.Dividends.Repositories;

public interface IDividendPaymentRepository
{
    Task<bool> HasPayments(int userId, CancellationToken ct = default);
    Task<DividendPayment?> Get(long id, CancellationToken ct = default);
    Task<IReadOnlyList<DividendDay>> GetDailyTotals(int userId, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<DividendPaymentPage> GetHistory(int userId, int page, int pageSize, CancellationToken ct = default);
    /// <summary>The owner's payments for the Transactions feed, newest first; a payment sits at UTC midnight of its payment date.</summary>
    Task<IReadOnlyList<DividendPaymentDto>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default);
    /// <summary>Cash received per payout currency for the owner's filtered range, ignoring the page limit and cursor.</summary>
    Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct = default);
    /// <summary>The distinct payment dates of the owner's filtered range, in no particular order, ignoring the page limit and cursor.</summary>
    Task<IReadOnlyList<DateOnly>> GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct = default);
    /// <summary>
    /// Top movers candidates: per currency, the <paramref name="take"/> largest inflows and the <paramref name="take"/> largest outflows by
    /// value among every entry the feed's history read would list for the same filters, however many pages that is. The boundary, <c>Take</c> and
    /// <c>IncludeDetails</c> of the query are ignored. Payments are always inflows; the title is the holding name or ticker.
    /// </summary>
    Task<IReadOnlyList<OwnerMover>> GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default);
    Task<IReadOnlyList<DividendHoldingOption>> GetHoldings(int userId, CancellationToken ct = default);
    Task<bool> HasHolding(int userId, long listingId, CancellationToken ct = default);
    Task<DividendPayment> Add(DividendPayment payment, CancellationToken ct = default);
    Task Save(CancellationToken ct = default);
    Task Delete(DividendPayment payment, CancellationToken ct = default);
}