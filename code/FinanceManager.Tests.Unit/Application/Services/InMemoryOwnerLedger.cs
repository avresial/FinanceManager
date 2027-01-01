using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Tests.Unit.Application.Services;

/// <summary>
/// An owner ledger held in memory that answers the owner readers the way the database does: pooled sums per partition
/// (currency for cash, bond definition for bonds) before the range plus the ordered entries inside it, and the labelled /
/// recurring-candidate views of the cash entries. Not a mock: it lets service tests assert on values instead of on how the readers were called.
/// </summary>
internal sealed class InMemoryOwnerLedger : ICashTransactionReader, IBondTransactionReader
{
    private sealed record Row(int PartitionId, long EntryId, DateTime PostingDate, decimal ValueChange,
        IReadOnlyList<int> LabelIds, string Description, string? ContractorDetails);

    /// <summary>The ids the tests use for cash partitions beside the two defaults.</summary>
    private static string CodeOf(int currencyId) =>
        currencyId switch { 0 => "PLN", 1 => "USD", 2 => "EUR", _ => throw new ArgumentOutOfRangeException(nameof(currencyId)) };

    private readonly List<Row> _rows = [];
    private long _nextEntryId = 1;

    public InMemoryOwnerLedger Add(int partitionId, DateTime postingDate, decimal valueChange) =>
        Add(partitionId, postingDate, valueChange, [], string.Empty);

    public InMemoryOwnerLedger Add(int partitionId, DateTime postingDate, decimal valueChange, IReadOnlyList<int> labelIds,
        string description = "", string? contractorDetails = null)
    {
        _rows.Add(new Row(partitionId, _nextEntryId++, postingDate, valueChange, labelIds, description, contractorDetails));
        return this;
    }

    public void RemoveLast() => _rows.RemoveAt(_rows.Count - 1);

    public Task<bool> HasAnyEntries(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return Task.FromResult(_rows.Count > 0);
    }

    public Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(int userId, DateTime asOf, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return Task.FromResult(Positions(_rows.Where(r => r.PostingDate <= asOf)));
    }

    public Task<IReadOnlyList<OwnerDailyChange>> GetDailyChanges(int userId, DateTime asOf, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // Newest day first: the reader promises no order.
        IReadOnlyList<OwnerDailyChange> changes = [.. _rows.Where(r => r.PostingDate <= asOf).GroupBy(r => (r.PartitionId, r.PostingDate.Date))
            .Select(g => new OwnerDailyChange(g.Key.PartitionId, g.Key.Date, g.Sum(r => r.ValueChange))).OrderByDescending(c => c.Day)];
        return Task.FromResult(changes);
    }

    public Task<OwnerLedgerRange> GetValueRange(int userId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (end < start) return Task.FromResult(OwnerLedgerRange.Empty);

        var points = _rows.Where(r => r.PostingDate >= start && r.PostingDate <= end)
            .OrderBy(r => r.PostingDate).ThenBy(r => r.EntryId)
            .Select(r => new OwnerLedgerPoint(r.PartitionId, r.EntryId, r.PostingDate, r.ValueChange)).ToList();
        return Task.FromResult(new OwnerLedgerRange(Positions(_rows.Where(r => r.PostingDate < start)), points));
    }

    public Task<IReadOnlyDictionary<int, decimal>> GetLabelTotals(int userId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        IReadOnlyDictionary<int, decimal> totals = _rows.Where(r => r.PostingDate >= start && r.PostingDate <= end)
            .SelectMany(r => r.LabelIds.Select(labelId => (labelId, r.ValueChange)))
            .GroupBy(x => x.labelId).ToDictionary(g => g.Key, g => g.Sum(x => x.ValueChange));
        return Task.FromResult(totals);
    }

    public Task<IReadOnlyList<LabeledCashEntry>> GetLabeledEntries(int userId, DateTime start, DateTime end,
        bool endInclusive = false, bool outflowsOnly = false, int? labelId = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        IReadOnlyList<LabeledCashEntry> entries = [.. _rows
            .Where(r => r.PostingDate >= start && (endInclusive ? r.PostingDate <= end : r.PostingDate < end))
            .Where(r => !outflowsOnly || r.ValueChange < 0)
            .Where(r => labelId is not int label || r.LabelIds.Contains(label))
            .OrderBy(r => r.PostingDate).ThenBy(r => r.EntryId)
            .Select(r => new LabeledCashEntry(r.PartitionId, r.PostingDate, r.ValueChange, r.LabelIds, r.EntryId))];
        return Task.FromResult(entries);
    }

    public Task<IReadOnlyList<RecurringCashCandidate>> GetRecurringCandidates(int userId, DateTime startInclusive, DateTime endExclusive, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        IReadOnlyList<RecurringCashCandidate> candidates = [.. _rows
            .Where(r => r.PostingDate >= startInclusive && r.PostingDate < endExclusive && r.ValueChange != 0)
            .Select(r => new RecurringCashCandidate(r.EntryId, r.PostingDate, r.ValueChange, r.Description, r.ContractorDetails, CodeOf(r.PartitionId)))];
        return Task.FromResult(candidates);
    }

    public Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetBalancesAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default) =>
        Task.FromResult(RunningTotalsAfter(userId, entryIds));

    public Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetPositionsAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default) =>
        Task.FromResult(RunningTotalsAfter(userId, entryIds));

    Task<IReadOnlyList<CashLogEntry>> ICashTransactionReader.GetByIds(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<BondLogEntry?> IBondTransactionReader.GetById(int userId, long entryId, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<string>> GetLabelNames(int userId, CancellationToken ct = default) => throw new NotSupportedException();

    Task<IReadOnlyList<CashLogEntry>> ICashTransactionReader.GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<CashLogEntry>> GetAlertHistory(int userId, OwnerHistoryQuery query,
        IReadOnlyList<CashAlertOutflowFilter> filters, CancellationToken ct = default) => throw new NotSupportedException();

    Task<IReadOnlyList<BondLogEntry>> IBondTransactionReader.GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<OwnerRangeTotal>> ICashTransactionReader.GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<OwnerRangeTotal>> IBondTransactionReader.GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<DateOnly>> ICashTransactionReader.GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<DateOnly>> IBondTransactionReader.GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<OwnerMover>> ICashTransactionReader.GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<OwnerMover>> IBondTransactionReader.GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct) =>
        throw new NotSupportedException();

    // The partition's sum over every row ordered at or before the entry (posting date, then entry id), as the readers compute it.
    private IReadOnlyDictionary<long, OwnerRunningTotal> RunningTotalsAfter(int userId, IReadOnlyCollection<long> entryIds)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return _rows.Where(r => entryIds.Contains(r.EntryId)).ToDictionary(r => r.EntryId, r => new OwnerRunningTotal(r.PartitionId, r.PostingDate, r.ValueChange, _rows
            .Where(o => o.PartitionId == r.PartitionId && (o.PostingDate < r.PostingDate || o.PostingDate == r.PostingDate && o.EntryId <= r.EntryId))
            .Sum(o => o.ValueChange)));
    }

    private static IReadOnlyList<OwnerLedgerPosition> Positions(IEnumerable<Row> rows) =>
        [.. rows.GroupBy(r => r.PartitionId).OrderBy(g => g.Key)
            .Select(g =>
            {
                var buys = g.Where(r => r.ValueChange > 0m).OrderBy(r => r.PostingDate).ThenBy(r => r.EntryId).ToList();
                var units = g.Sum(r => r.ValueChange);
                LedgerPurchase? purchases = null;
                if (units > 0m && buys.Count > 1)
                    foreach (var buy in buys)
                        purchases = new LedgerPurchase(DateOnly.FromDateTime(buy.PostingDate), buy.ValueChange, purchases);
                return new OwnerLedgerPosition(g.Key, units, g.Max(r => r.PostingDate), buys.LastOrDefault()?.PostingDate)
                {
                    Purchases = purchases,
                };
            })];
}