using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Transactions.Bonds.Repositories;

public interface IBondTransactionReader
{
    Task<IReadOnlyList<BondLogEntry>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// The summed units (<c>ValueChange</c>) and the entry count per bond currency of every entry <see cref="GetHistory"/> would list for the
    /// same range, currency and search filters, however many pages that is. <c>Take</c>, the boundary and <c>IncludeDetails</c> are ignored.
    /// </summary>
    Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// The distinct UTC days with at least one entry <see cref="GetHistory"/> would list for the same filters, however many pages that is,
    /// in no particular order. <c>Take</c>, the boundary and <c>IncludeDetails</c> are ignored.
    /// </summary>
    Task<IReadOnlyList<DateOnly>> GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// Top movers candidates: per currency, the <paramref name="take"/> largest inflows and the <paramref name="take"/> largest outflows by
    /// value among every entry <see cref="GetHistory"/> would list for the same filters, however many pages that is. The boundary, <c>Take</c> and
    /// <c>IncludeDetails</c> of the query are ignored.
    /// The amount is in units and the value is units times the bond's unit value in the bond's currency; entries whose bond is missing are skipped.
    /// The title is the bond name, the detail the first label.
    /// </summary>
    Task<IReadOnlyList<OwnerMover>> GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct = default);

    /// <summary>One entry of the owner (linked to an account or not) with its bond name, currency and labels; null when it is missing or belongs to someone else.</summary>
    Task<BondLogEntry?> GetById(int userId, long entryId, CancellationToken ct = default);

    /// <summary>Distinct short names of the currencies of the bonds the user has entries in.</summary>
    Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default);

    /// <summary>Distinct names of the labels on the user's bond entries.</summary>
    Task<IReadOnlyList<string>> GetLabelNames(int userId, CancellationToken ct = default);

    /// <summary>
    /// The pooled units per bond definition (sum of <c>ValueChange</c>, linked to an account or not) of entries posted on or before <paramref name="asOf"/>,
    /// with the latest posting and purchase dates and the purchases needed to price the remaining units in FIFO order.
    /// </summary>
    Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(int userId, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// The opening positions with purchase dates for their remaining lots before <paramref name="start"/> plus every entry in [<paramref name="start"/>, <paramref name="end"/>]
    /// ordered by posting date, then entry id. Returns an empty range when <paramref name="end"/> is before <paramref name="start"/>.
    /// </summary>
    Task<OwnerLedgerRange> GetValueRange(int userId, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>
    /// The pooled units held after each of the owner's entries with these ids: the sum of <c>ValueChange</c> over every entry of the owner in
    /// the same bond definition ordered at or before it (posting date, then entry id). Ids that are missing or belong to someone else are omitted.
    /// Each total includes the entry values used to compute it so callers can detect concurrent edits.
    /// </summary>
    Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetPositionsAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default);

    /// <summary>True when the user has at least one bond entry, linked to an account or not.</summary>
    Task<bool> HasAnyEntries(int userId, CancellationToken ct = default);
}