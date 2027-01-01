using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Transactions.Cash.Repositories;

public interface ICashTransactionReader
{
    /// <summary>
    /// Reads an owner's history. A <see cref="CashRulePreviewQuery"/> restricts it to candidates for a draft rule.
    /// </summary>
    Task<IReadOnlyList<CashLogEntry>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default);

    /// <summary>
    /// One history page restricted to the union of the supplied outflow filters, applied before paging.
    /// Includes labels when a filter matches by label ID.
    /// </summary>
    Task<IReadOnlyList<CashLogEntry>> GetAlertHistory(int userId, OwnerHistoryQuery query,
        IReadOnlyList<CashAlertOutflowFilter> filters, CancellationToken ct = default);

    /// <summary>
    /// The summed <c>ValueChange</c> and the entry count per currency of every entry <see cref="GetHistory"/> would list for the same range,
    /// currency and search filters, however many pages that is. <c>Take</c>, the boundary and <c>IncludeDetails</c> are ignored.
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
    /// <c>IncludeDetails</c> of the query are ignored. The value is the amount; the title is the description or counterparty, the detail the first label.
    /// </summary>
    Task<IReadOnlyList<OwnerMover>> GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct = default);

    /// <summary>
    /// The owner's entries with exactly these ids, linked to an account or not, with their labels, newest first (posting date, then entry id, descending).
    /// Ids that are missing or belong to someone else are skipped; duplicates count once.
    /// </summary>
    Task<IReadOnlyList<CashLogEntry>> GetByIds(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default);

    /// <summary>Distinct short names of the currencies the user has cash entries in.</summary>
    Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default);

    /// <summary>Distinct names of the labels on the user's cash entries.</summary>
    Task<IReadOnlyList<string>> GetLabelNames(int userId, CancellationToken ct = default);

    /// <summary>
    /// The pooled balance per currency (sum of <c>ValueChange</c>, linked to an account or not) of entries posted on or before <paramref name="asOf"/>.
    /// Currencies without entries are omitted; net zero and negative balances are kept.
    /// </summary>
    Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(int userId, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// The pooled balance per currency before <paramref name="start"/> plus every entry in [<paramref name="start"/>, <paramref name="end"/>]
    /// ordered by posting date, then entry id. Returns an empty range when <paramref name="end"/> is before <paramref name="start"/>.
    /// </summary>
    Task<OwnerLedgerRange> GetValueRange(int userId, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>
    /// The net change per currency and UTC day of every entry posted up to <paramref name="asOf"/>, in no particular order. Days without
    /// entries are omitted, so the running sum per currency gives each day's closing balance without reading every entry.
    /// </summary>
    Task<IReadOnlyList<OwnerDailyChange>> GetDailyChanges(int userId, DateTime asOf, CancellationToken ct = default);

    /// <summary>
    /// The running balance after each of the owner's entries with these ids: the sum of <c>ValueChange</c> over every entry of the owner in
    /// the same currency ordered at or before it (posting date, then entry id). Filters never apply, so it is the pooled ledger balance.
    /// Ids that are missing or belong to someone else are omitted.
    /// Each total includes the entry values used to compute it so callers can detect concurrent edits.
    /// </summary>
    Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetBalancesAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default);

    /// <summary>True when the user has at least one cash entry, linked to an account or not.</summary>
    Task<bool> HasAnyEntries(int userId, CancellationToken ct = default);

    /// <summary>
    /// The summed <c>ValueChange</c> per label id of the entries posted in [<paramref name="start"/>, <paramref name="end"/>] (both inclusive).
    /// An entry with several labels counts towards each of them; labels without entries are omitted.
    /// </summary>
    Task<IReadOnlyDictionary<int, decimal>> GetLabelTotals(int userId, DateTime start, DateTime end, CancellationToken ct = default);

    /// <summary>
    /// The entries posted in [<paramref name="start"/>, <paramref name="end"/>] (<paramref name="end"/> excluded unless <paramref name="endInclusive"/>) with the ids of all their labels.
    /// <paramref name="outflowsOnly"/> keeps negative changes; <paramref name="labelId"/> keeps entries carrying that label. Returns an empty list when <paramref name="end"/> is before <paramref name="start"/>.
    /// </summary>
    Task<IReadOnlyList<LabeledCashEntry>> GetLabeledEntries(int userId, DateTime start, DateTime end,
        bool endInclusive = false, bool outflowsOnly = false, int? labelId = null, CancellationToken ct = default);

    /// <summary>The non-zero entries posted in [<paramref name="startInclusive"/>, <paramref name="endExclusive"/>), the input of recurring-payment detection.</summary>
    Task<IReadOnlyList<RecurringCashCandidate>> GetRecurringCandidates(int userId, DateTime startInclusive, DateTime endExclusive, CancellationToken ct = default);
}