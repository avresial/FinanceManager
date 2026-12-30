using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Shared;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;

public class BondTransactionRepository(AppDbContext context) : IBondTransactionReader
{
    public async Task<IReadOnlyList<BondLogEntry>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (query.Take <= 0) return [];
        var page = await HistoryRows(userId, query).OrderByDescending(x => x.Entry.PostingDate).ThenByDescending(x => x.Entry.EntryId)
            .Take(query.Take).Select(x => new BondLogEntry(x.Entry.EntryId, x.Entry.PostingDate,
                x.Entry.ValueChange, x.Entry.Description, x.Entry.BondDetailsId, x.Currency, x.BondName, Array.Empty<FinancialLabel>())).ToListAsync(ct);
        if (!query.IncludeDetails || page.Count == 0) return page;

        var labels = await LabelsByEntry([.. page.Select(x => x.EntryId)], ct);
        return [.. page.Select(x => x with { Labels = labels.GetValueOrDefault(x.EntryId) ?? [] })];
    }

    public async Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var totals = await HistoryRows(userId, query with { Boundary = null }).GroupBy(x => x.Currency)
            .Select(g => new { Currency = g.Key, Net = g.Sum(x => x.Entry.ValueChange), Count = g.Count() }).ToListAsync(ct);
        return [.. totals.Select(x => new OwnerRangeTotal(x.Currency, x.Net, x.Count))];
    }

    public async Task<IReadOnlyList<DateOnly>> GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var days = await HistoryRows(userId, query with { Boundary = null }).Select(x => x.Entry.PostingDate.Date).Distinct().ToListAsync(ct);
        return [.. days.Select(DateOnly.FromDateTime)];
    }

    public async Task<IReadOnlyList<OwnerMover>> GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        // An entry whose bond definition is missing has no currency or unit value to rank by.
        var rows = HistoryRows(userId, query with { Boundary = null }).Where(x => x.Currency != null && x.UnitValue != null);
        // The caller converts each currency at one rate, which keeps its order, so only a currency's own largest entries can make the cut.
        var currencies = await rows.Select(x => x.Currency!).Distinct().ToListAsync(ct);
        List<OwnerMover> movers = [];
        foreach (var currency in currencies)
        {
            var inCurrency = rows.Where(x => x.Currency == currency);
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Entry.ValueChange > 0).OrderByDescending(x => x.Entry.ValueChange * x.UnitValue!.Value), take, ct));
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Entry.ValueChange < 0).OrderBy(x => x.Entry.ValueChange * x.UnitValue!.Value), take, ct));
        }
        if (movers.Count == 0) return movers;

        var labels = await LabelsByEntry([.. movers.Select(x => x.EntryId)], ct);
        return [.. movers.Select(x => x with { Detail = labels.GetValueOrDefault(x.EntryId)?.FirstOrDefault()?.Name })];
    }

    private static Task<List<OwnerMover>> TopMovers(IOrderedQueryable<HistoryRow> rows, int take, CancellationToken ct) =>
        rows.ThenByDescending(x => x.Entry.PostingDate).ThenByDescending(x => x.Entry.EntryId).Take(take)
            .Select(x => new OwnerMover(x.Entry.EntryId, x.Entry.PostingDate, x.Currency, x.Entry.ValueChange,
                x.Entry.ValueChange * x.UnitValue!.Value, x.BondName, null))
            .ToListAsync(ct);

    // The labels of the already owner-scoped bond entry ids in one flat streaming read.
    private Task<Dictionary<long, List<FinancialLabel>>> LabelsByEntry(long[] ids, CancellationToken ct) =>
        OwnerEntryLabels.ReadByEntry(
            from label in context.FinancialLabels.AsNoTracking()
            where EF.Property<long?>(label, "BondAccountEntryEntryId") != null
                && ids.Contains(EF.Property<long?>(label, "BondAccountEntryEntryId")!.Value)
            join classification in context.FinancialLabelClassifications.AsNoTracking() on label.Id equals classification.LabelId into classifications
            from classification in classifications.DefaultIfEmpty()
            select new OwnerEntryLabels.Row
            {
                EntryId = EF.Property<long>(label, "BondAccountEntryEntryId"),
                LabelId = label.Id,
                LabelName = label.Name,
                ClassificationId = classification != null ? classification.Id : null,
                ClassificationKind = classification != null ? classification.Kind : null,
                ClassificationValue = classification != null ? classification.Value : null
            },
            ct);

    // The owner's entries matching the history filters (range, cursor, direction, labels, currency codes and search), with their bond's currency code and name.
    private IQueryable<HistoryRow> HistoryRows(int userId, OwnerHistoryQuery query)
    {
        var entries = context.BondEntries.AsNoTracking().Where(e => e.UserId == userId);
        if (query.Start is DateTime start) entries = entries.Where(e => e.PostingDate >= start);
        if (query.End is DateTime end) entries = entries.Where(e => e.PostingDate <= end);
        if (query.Boundary is OwnerHistoryBoundary cursor)
        {
            // Redundant next to the OR below, but lets the index start at the cursor instead of filtering every newer row.
            entries = entries.Where(e => e.PostingDate <= cursor.Date);
            entries = entries.Where(e => e.PostingDate < cursor.Date || e.PostingDate == cursor.Date &&
                (cursor.IncludeEqualId ? e.EntryId <= cursor.EntryId : e.EntryId < cursor.EntryId));
        }
        // The units change is the direction: units bought come in, units redeemed or sold go out.
        if (query.Direction == TransactionFlow.In) entries = entries.Where(e => e.ValueChange > 0);
        else if (query.Direction == TransactionFlow.Out) entries = entries.Where(e => e.ValueChange < 0);
        // Stored names are trimmed too: a label saved as " Rent " is offered (and selected) as "Rent".
        if (query.NormalizedLabels() is { Count: > 0 } labelNames)
            entries = entries.Where(e => e.Labels.Any(l => labelNames.Contains(l.Name.Trim().ToUpper())));

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToUpperInvariant();
            // Match bond IDs before joining the metadata used for the result.
            entries = entries.Where(e => e.Description.ToUpper().Contains(term) ||
                context.Bonds.Where(b => b.Name != null && b.Name.ToUpper().Contains(term))
                    .Select(b => b.Id).Contains(e.BondDetailsId) ||
                e.Labels.Any(l => l.Name.ToUpper().Contains(term)));
        }

        // A bond definition that is missing keeps its entry visible, just without a currency or name.
        var rows = from e in entries
                   join b in context.Bonds on e.BondDetailsId equals b.Id into bonds
                   from b in bonds.DefaultIfEmpty()
                   select new HistoryRow
                   {
                       Entry = e,
                       Currency = b != null ? b.Currency.ShortName : null,
                       BondName = b != null ? b.Name : null,
                       UnitValue = b != null ? b.UnitValue : null
                   };
        if (query.NormalizedCurrencies() is { Count: > 0 } currencies)
            rows = rows.Where(x => x.Currency != null && currencies.Contains(x.Currency.ToUpper()));
        return rows;
    }

    public async Task<BondLogEntry?> GetById(int userId, long entryId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // A bond definition that is missing keeps its entry visible, just without a currency or name.
        return await (from e in context.BondEntries.AsNoTracking().Where(e => e.UserId == userId && e.EntryId == entryId)
                      join b in context.Bonds on e.BondDetailsId equals b.Id into bonds
                      from b in bonds.DefaultIfEmpty()
                      select new BondLogEntry(e.EntryId, e.PostingDate, e.ValueChange, e.Description, e.BondDetailsId,
                          b != null ? b.Currency.ShortName : null, b != null ? b.Name : null,
                          e.Labels.Select(l => new FinancialLabel { Id = l.Id, Name = l.Name, Classifications = l.Classifications.ToList() }).ToList()))
            .AsSplitQuery().FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var bondIds = context.BondEntries.Where(e => e.UserId == userId).Select(e => e.BondDetailsId);
        return await context.Bonds.AsNoTracking().Where(b => bondIds.Contains(b.Id)).Select(b => b.Currency.ShortName).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetLabelNames(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await context.BondEntries.AsNoTracking().Where(e => e.UserId == userId)
            .SelectMany(e => e.Labels).Select(l => l.Name).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(int userId, DateTime asOf, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var asOfUtc = OwnerLedgerTimestamps.ToUtc(asOf);
        return await Positions(OwnerEntries(userId).Where(e => e.PostingDate <= asOfUtc), ct);
    }

    public async Task<OwnerLedgerRange> GetValueRange(int userId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var startUtc = OwnerLedgerTimestamps.ToUtc(start);
        var endUtc = OwnerLedgerTimestamps.ToUtc(end);
        if (endUtc < startUtc) return OwnerLedgerRange.Empty;

        var opening = await Positions(OwnerEntries(userId).Where(e => e.PostingDate < startUtc), ct);
        var points = await OwnerEntries(userId).Where(e => e.PostingDate >= startUtc && e.PostingDate <= endUtc)
            .OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)
            .Select(e => new OwnerLedgerPoint(e.BondDetailsId, e.EntryId, e.PostingDate, e.ValueChange)).ToListAsync(ct);
        return new OwnerLedgerRange(opening, points);
    }

    public Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetPositionsAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var ledger = OwnerEntries(userId).Select(e => new OwnerRunningTotals.Row
        {
            PartitionId = e.BondDetailsId,
            EntryId = e.EntryId,
            PostingDate = e.PostingDate,
            ValueChange = e.ValueChange
        });
        return context.Database.IsNpgsql()
            ? PostgreSqlOwnerRunningTotals.After(context, PostgreSqlOwnerRunningTotals.Ledger.Bond, userId, ledger, entryIds, ct)
            : OwnerRunningTotals.After(ledger, entryIds, ct);
    }

    public async Task<bool> HasAnyEntries(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await OwnerEntries(userId).AnyAsync(ct);
    }

    private IQueryable<BondEntry> OwnerEntries(int userId) => context.BondEntries.AsNoTracking().Where(e => e.UserId == userId);

    private static async Task<List<OwnerLedgerPosition>> Positions(IQueryable<BondEntry> entries, CancellationToken ct)
    {
        var balances = await entries.GroupBy(e => e.BondDetailsId).Select(g => new
        {
            Id = g.Key,
            Units = g.Sum(e => e.ValueChange),
            LastPosting = g.Max(e => e.PostingDate),
            LastPurchase = g.Max(e => e.ValueChange > 0m ? (DateTime?)e.PostingDate : null),
            PurchaseCount = g.Count(e => e.ValueChange > 0m),
        }).ToListAsync(ct);

        // The grouped dates suffice for a single purchase. Read the other open positions' purchases
        // in one batch, with exactly the same owner and cutoff as the balances. FIFO needs no sale history.
        var multiple = balances.Where(b => b.Units > 0m && b.PurchaseCount > 1).Select(b => b.Id).ToArray();
        Dictionary<int, LedgerPurchase> purchases = [];
        if (multiple.Length > 0)
        {
            var buys = await entries.Where(e => multiple.Contains(e.BondDetailsId) && e.ValueChange > 0m)
                .OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)
                .Select(e => new { e.BondDetailsId, e.PostingDate, e.ValueChange }).ToListAsync(ct);
            foreach (var buy in buys)
                purchases[buy.BondDetailsId] = new LedgerPurchase(DateOnly.FromDateTime(buy.PostingDate),
                    buy.ValueChange, purchases.GetValueOrDefault(buy.BondDetailsId));
        }

        return [.. balances.Select(b => new OwnerLedgerPosition(b.Id, b.Units, b.LastPosting, b.LastPurchase)
        {
            Purchases = purchases.GetValueOrDefault(b.Id),
        })];
    }

    private sealed class HistoryRow
    {
        public required BondEntry Entry { get; init; }
        public string? Currency { get; init; }
        public string? BondName { get; init; }
        public decimal? UnitValue { get; init; }
    }
}