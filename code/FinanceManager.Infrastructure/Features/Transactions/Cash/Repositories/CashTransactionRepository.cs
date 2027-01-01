using FinanceManager.Domain.Alerts.Enums;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Shared;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;

public class CashTransactionRepository(AppDbContext context) : ICashTransactionReader
{
    private DbSet<Dictionary<string, object>> CashLabelLinks =>
        context.Set<Dictionary<string, object>>("CurrencyAccountEntryFinancialLabel");

    public Task<IReadOnlyList<CashLogEntry>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default) =>
        ReadHistoryPage(userId, query, null, ct);

    public Task<IReadOnlyList<CashLogEntry>> GetAlertHistory(int userId, OwnerHistoryQuery query,
        IReadOnlyList<CashAlertOutflowFilter> filters, CancellationToken ct = default)
    {
        var alertQuery = query with { Direction = TransactionFlow.Out, IncludeDetails = filters.Any(filter => filter.LabelId.HasValue) };
        Expression<Func<CashEntry, bool>> matches = entry => false;
        foreach (var filter in filters)
        {
            var clause = MatchAlertOutflow(filter, query.Start);
            matches = Expression.Lambda<Func<CashEntry, bool>>(
                Expression.OrElse(matches.Body, Expression.Invoke(clause, matches.Parameters[0])),
                matches.Parameters);
        }

        return ReadHistoryPage(userId, alertQuery, matches, ct);
    }

    private Expression<Func<CashEntry, bool>> MatchAlertOutflow(CashAlertOutflowFilter filter, DateTime? historyStart)
    {
        var start = filter.Start;
        var currencyId = filter.CurrencyId;
        Expression<Func<CashEntry, bool>> scope = historyStart is DateTime earliest && start <= earliest
            ? entry => entry.CurrencyId == currencyId
            : entry => entry.CurrencyId == currencyId && entry.PostingDate >= start;

        Expression<Func<CashEntry, bool>> condition;
        if (filter.LabelId is int labelId)
        {
            var links = CashLabelLinks;
            condition = entry => links.Any(link => EF.Property<long>(link, "CurrencyAccountEntryEntryId") == entry.EntryId
                && EF.Property<int>(link, "LabelsId") == labelId);
        }
        else
        {
            condition = MatchAlertAmount(filter);
        }

        return Expression.Lambda<Func<CashEntry, bool>>(
            Expression.AndAlso(scope.Body, Expression.Invoke(condition, scope.Parameters[0])),
            scope.Parameters);
    }

    private static Expression<Func<CashEntry, bool>> MatchAlertAmount(CashAlertOutflowFilter filter)
    {
        // History already excludes inflows, so comparing the signed column reverses the magnitude comparison.
        var threshold = -filter.AmountThreshold;
        return filter.AmountComparison switch
        {
            AlertComparisonOperator.GreaterThan => entry => entry.ValueChange < threshold,
            AlertComparisonOperator.GreaterThanOrEqual => entry => entry.ValueChange <= threshold,
            AlertComparisonOperator.LessThan => entry => entry.ValueChange > threshold,
            AlertComparisonOperator.LessThanOrEqual => entry => entry.ValueChange >= threshold,
            AlertComparisonOperator.Equal => entry => entry.ValueChange == threshold,
            AlertComparisonOperator.NotEqual => entry => entry.ValueChange != threshold,
            _ => throw new ArgumentOutOfRangeException(nameof(filter), "An amount filter requires a comparison.")
        };
    }

    private async Task<IReadOnlyList<CashLogEntry>> ReadHistoryPage(int userId, OwnerHistoryQuery query,
        Expression<Func<CashEntry, bool>>? alertMatch, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (query.Take <= 0) return [];
        var page = await HistoryRows(userId, query, alertMatch).OrderByDescending(x => x.Entry.PostingDate).ThenByDescending(x => x.Entry.EntryId)
            .Take(query.Take).Select(x => new CashLogEntry(x.Entry.EntryId, x.Entry.PostingDate,
                x.Entry.ValueChange, x.Entry.Description, x.Entry.CurrencyId, x.Currency, x.Entry.ContractorDetails, Array.Empty<FinancialLabel>())).ToListAsync(ct);
        if (!query.IncludeDetails || page.Count == 0) return page;

        var labels = await LabelsByEntry([.. page.Select(x => x.EntryId)], ct);
        return [.. page.Select(x => x with { Labels = labels.GetValueOrDefault(x.EntryId) ?? [] })];
    }

    public async Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // Grouped by the currency id, a plain column every provider groups on; the codes are looked up afterwards.
        var totals = await HistoryRows(userId, query with { Boundary = null }).GroupBy(x => x.Entry.CurrencyId)
            .Select(g => new { CurrencyId = g.Key, Net = g.Sum(x => x.Entry.ValueChange), Count = g.Count() }).ToListAsync(ct);
        if (totals.Count == 0) return [];

        var ids = totals.Select(x => x.CurrencyId).ToArray();
        var codes = await context.Currencies.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.ShortName, ct);
        return [.. totals.Select(x => new OwnerRangeTotal(codes.GetValueOrDefault(x.CurrencyId), x.Net, x.Count))];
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
        var rows = HistoryRows(userId, query with { Boundary = null });
        // The caller converts each currency at one rate, which keeps its order, so only a currency's own largest entries can make the cut.
        var currencyIds = await rows.Select(x => x.Entry.CurrencyId).Distinct().ToListAsync(ct);
        List<OwnerMover> movers = [];
        foreach (var currencyId in currencyIds)
        {
            var inCurrency = rows.Where(x => x.Entry.CurrencyId == currencyId);
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Entry.ValueChange > 0).OrderByDescending(x => x.Entry.ValueChange), take, ct));
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Entry.ValueChange < 0).OrderBy(x => x.Entry.ValueChange), take, ct));
        }
        if (movers.Count == 0) return movers;

        var labels = await LabelsByEntry([.. movers.Select(x => x.EntryId)], ct);
        return [.. movers.Select(x => x with { Detail = labels.GetValueOrDefault(x.EntryId)?.FirstOrDefault()?.Name })];
    }

    private static async Task<List<OwnerMover>> TopMovers(IOrderedQueryable<HistoryRow> rows, int take, CancellationToken ct)
    {
        var picked = await rows.ThenByDescending(x => x.Entry.PostingDate).ThenByDescending(x => x.Entry.EntryId).Take(take)
            .Select(x => new { x.Entry.EntryId, x.Entry.PostingDate, x.Currency, x.Entry.ValueChange, x.Entry.Description, x.Entry.ContractorDetails })
            .ToListAsync(ct);
        return [.. picked.Select(x => new OwnerMover(x.EntryId, x.PostingDate, x.Currency, x.ValueChange, x.ValueChange,
            string.IsNullOrWhiteSpace(x.Description) ? x.ContractorDetails : x.Description, null))];
    }

    // The owner's entries matching the history filters (range, cursor, direction, currency codes and search), with each entry's currency code.
    private IQueryable<HistoryRow> HistoryRows(int userId, OwnerHistoryQuery query, Expression<Func<CashEntry, bool>>? alertMatch = null)
    {
        var entries = context.CurrencyEntries.AsNoTracking().Where(e => e.UserId == userId);
        if (query.Start is DateTime start) entries = entries.Where(e => e.PostingDate >= start);
        if (query.End is DateTime end) entries = entries.Where(e => e.PostingDate <= end);
        if (query is CashRulePreviewQuery rulePreview)
            entries = CashRulePreviewFilter.Apply(entries, rulePreview.Conditions, context.Database.IsSqlServer());
        if (query.Boundary is OwnerHistoryBoundary cursor)
        {
            // Redundant next to the OR below, but lets the index start at the cursor instead of filtering every newer row.
            entries = entries.Where(e => e.PostingDate <= cursor.Date);
            entries = entries.Where(e => e.PostingDate < cursor.Date || e.PostingDate == cursor.Date &&
                (cursor.IncludeEqualId ? e.EntryId <= cursor.EntryId : e.EntryId < cursor.EntryId));
        }
        if (query.Direction == TransactionFlow.In) entries = entries.Where(e => e.ValueChange > 0);
        else if (query.Direction == TransactionFlow.Out) entries = entries.Where(e => e.ValueChange < 0);
        if (alertMatch is not null) entries = entries.Where(alertMatch);
        // Stored names are trimmed too: a label saved as " Rent " is offered (and selected) as "Rent".
        if (query.NormalizedLabels() is { Count: > 0 } labelNames)
            entries = entries.Where(e => e.Labels.Any(l => labelNames.Contains(l.Name.Trim().ToUpper())));
        if (query.NormalizedCurrencies() is { Count: > 0 } currencies)
            entries = entries.Where(e => context.Currencies
                .Where(c => c.ShortName != null && currencies.Contains(c.ShortName.ToUpper()))
                .Select(c => c.Id).Contains(e.CurrencyId));

        var rows = entries.Select(e => new HistoryRow
        {
            Entry = e,
            Currency = context.Currencies.Where(c => c.Id == e.CurrencyId).Select(c => c.ShortName).FirstOrDefault()
        });
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToUpperInvariant();
            rows = rows.Where(x => x.Entry.Description.ToUpper().Contains(term) ||
                x.Entry.ContractorDetails != null && x.Entry.ContractorDetails.ToUpper().Contains(term) ||
                x.Entry.Labels.Any(l => l.Name.ToUpper().Contains(term)));
        }
        return rows;
    }

    public async Task<IReadOnlyList<CashLogEntry>> GetByIds(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var ids = entryIds.Distinct().ToArray();
        if (ids.Length == 0) return [];

        var rows = await context.CurrencyEntries.AsNoTracking()
            .Where(e => e.UserId == userId && ids.Contains(e.EntryId))
            .Select(e => new
            {
                Entry = e,
                Currency = context.Currencies.Where(c => c.Id == e.CurrencyId).Select(c => c.ShortName).FirstOrDefault()
            })
            .OrderByDescending(x => x.Entry.PostingDate).ThenByDescending(x => x.Entry.EntryId)
            .Select(x => new CashLogEntry(x.Entry.EntryId, x.Entry.PostingDate, x.Entry.ValueChange,
                x.Entry.Description, x.Entry.CurrencyId, x.Currency, x.Entry.ContractorDetails, Array.Empty<FinancialLabel>()))
            .ToListAsync(ct);
        if (rows.Count == 0) return rows;

        var labels = await LabelsByEntry([.. rows.Select(x => x.EntryId)], ct);
        return [.. rows.Select(x => x with { Labels = labels.GetValueOrDefault(x.EntryId) ?? [] })];
    }

    public async Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var currencyIds = context.CurrencyEntries.Where(e => e.UserId == userId).Select(e => e.CurrencyId);
        return await context.Currencies.AsNoTracking().Where(c => currencyIds.Contains(c.Id)).Select(c => c.ShortName).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetLabelNames(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await context.CurrencyEntries.AsNoTracking().Where(e => e.UserId == userId)
            .SelectMany(e => e.Labels).Select(l => l.Name).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<OwnerLedgerPosition>> GetPositions(int userId, DateTime asOf, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var asOfUtc = OwnerLedgerTimestamps.ToUtc(asOf);
        return await Positions(OwnerEntries(userId).Where(e => e.PostingDate <= asOfUtc)).ToListAsync(ct);
    }

    public async Task<OwnerLedgerRange> GetValueRange(int userId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var startUtc = OwnerLedgerTimestamps.ToUtc(start);
        var endUtc = OwnerLedgerTimestamps.ToUtc(end);
        if (endUtc < startUtc) return OwnerLedgerRange.Empty;

        // Two plain sequential reads: the grouped balance before the range, then the range's deltas.
        var opening = await Positions(OwnerEntries(userId).Where(e => e.PostingDate < startUtc)).ToListAsync(ct);
        var points = await OwnerEntries(userId).Where(e => e.PostingDate >= startUtc && e.PostingDate <= endUtc)
            .OrderBy(e => e.PostingDate).ThenBy(e => e.EntryId)
            .Select(e => new OwnerLedgerPoint(e.CurrencyId, e.EntryId, e.PostingDate, e.ValueChange)).ToListAsync(ct);
        return new OwnerLedgerRange(opening, points);
    }

    public async Task<IReadOnlyList<OwnerDailyChange>> GetDailyChanges(int userId, DateTime asOf, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var asOfUtc = OwnerLedgerTimestamps.ToUtc(asOf);
        return await OwnerEntries(userId).Where(e => e.PostingDate <= asOfUtc)
            .GroupBy(e => new { e.CurrencyId, e.PostingDate.Date })
            .Select(g => new OwnerDailyChange(g.Key.CurrencyId, g.Key.Date, g.Sum(e => e.ValueChange))).ToListAsync(ct);
    }

    public Task<IReadOnlyDictionary<long, OwnerRunningTotal>> GetBalancesAfter(int userId, IReadOnlyCollection<long> entryIds, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var ledger = OwnerEntries(userId).Select(e => new OwnerRunningTotals.Row
        {
            PartitionId = e.CurrencyId,
            EntryId = e.EntryId,
            PostingDate = e.PostingDate,
            ValueChange = e.ValueChange
        });
        return context.Database.IsNpgsql()
            ? PostgreSqlOwnerRunningTotals.After(context, PostgreSqlOwnerRunningTotals.Ledger.Cash, userId, ledger, entryIds, ct)
            : OwnerRunningTotals.After(ledger, entryIds, ct);
    }

    public async Task<bool> HasAnyEntries(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await OwnerEntries(userId).AnyAsync(ct);
    }

    public async Task<IReadOnlyDictionary<int, decimal>> GetLabelTotals(int userId, DateTime start, DateTime end, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var startUtc = OwnerLedgerTimestamps.ToUtc(start);
        var endUtc = OwnerLedgerTimestamps.ToUtc(end);
        if (endUtc < startUtc) return new Dictionary<int, decimal>();

        var totals = await LabelLinks(EntriesBetween(userId, startUtc, endUtc, endInclusive: true))
            .GroupBy(x => x.LabelId).Select(g => new { LabelId = g.Key, Total = g.Sum(x => x.ValueChange) }).ToListAsync(ct);
        return totals.ToDictionary(x => x.LabelId, x => x.Total);
    }

    public async Task<IReadOnlyList<LabeledCashEntry>> GetLabeledEntries(int userId, DateTime start, DateTime end,
        bool endInclusive = false, bool outflowsOnly = false, int? labelId = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var startUtc = OwnerLedgerTimestamps.ToUtc(start);
        var endUtc = OwnerLedgerTimestamps.ToUtc(end);
        if (endInclusive ? endUtc < startUtc : endUtc <= startUtc) return [];

        var entries = EntriesBetween(userId, startUtc, endUtc, endInclusive);
        if (outflowsOnly) entries = entries.Where(e => e.ValueChange < 0);
        if (labelId is int label) entries = entries.Where(e => e.Labels.Any(l => l.Id == label));

        // Two reads over the same predicate (no id list to outgrow a parameter limit): the entries, then their label links.
        var rows = await entries.Select(e => new { e.EntryId, CurrencyId = e.CurrencyId, e.PostingDate, e.ValueChange }).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var labelLinks = await LabelLinks(entries).Select(x => new { x.EntryId, x.LabelId }).ToListAsync(ct);
        var labelIdsByEntry = labelLinks.GroupBy(x => x.EntryId).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)[.. g.Select(x => x.LabelId)]);
        return [.. rows.Select(r => new LabeledCashEntry(r.CurrencyId, r.PostingDate, r.ValueChange, labelIdsByEntry.GetValueOrDefault(r.EntryId) ?? [], r.EntryId))];
    }

    public async Task<IReadOnlyList<RecurringCashCandidate>> GetRecurringCandidates(int userId, DateTime startInclusive, DateTime endExclusive, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var startUtc = OwnerLedgerTimestamps.ToUtc(startInclusive);
        var endUtc = OwnerLedgerTimestamps.ToUtc(endExclusive);
        if (endUtc <= startUtc) return [];

        return await EntriesBetween(userId, startUtc, endUtc, endInclusive: false).Where(e => e.ValueChange != 0)
            .Select(e => new RecurringCashCandidate(e.EntryId, e.PostingDate, e.ValueChange, e.Description, e.ContractorDetails,
                context.Currencies.Where(c => c.Id == e.CurrencyId).Select(c => c.ShortName).FirstOrDefault())).ToListAsync(ct);
    }

    // The labels of the already owner-scoped entry ids in one flat streaming read, reusing each distinct label instance across rows.
    private Task<Dictionary<long, List<FinancialLabel>>> LabelsByEntry(long[] ids, CancellationToken ct) =>
        OwnerEntryLabels.ReadByEntry(
            from link in CashLabelLinks.AsNoTracking()
            where ids.Contains(EF.Property<long>(link, "CurrencyAccountEntryEntryId"))
            join label in context.FinancialLabels.AsNoTracking() on EF.Property<int>(link, "LabelsId") equals label.Id
            join classification in context.FinancialLabelClassifications.AsNoTracking() on label.Id equals classification.LabelId into classifications
            from classification in classifications.DefaultIfEmpty()
            select new OwnerEntryLabels.Row
            {
                EntryId = EF.Property<long>(link, "CurrencyAccountEntryEntryId"),
                LabelId = label.Id,
                LabelName = label.Name,
                ClassificationId = classification != null ? classification.Id : null,
                ClassificationKind = classification != null ? classification.Kind : null,
                ClassificationValue = classification != null ? classification.Value : null
            },
            ct);

    // The entries' label links as plain join-table rows: a join the database plans freely, where navigating the collection would need APPLY.
    private IQueryable<EntryLabelLink> LabelLinks(IQueryable<CashEntry> entries) =>
        CashLabelLinks
            .Join(entries, link => EF.Property<long>(link, "CurrencyAccountEntryEntryId"), entry => entry.EntryId,
                (link, entry) => new EntryLabelLink { EntryId = entry.EntryId, LabelId = EF.Property<int>(link, "LabelsId"), ValueChange = entry.ValueChange });

    private sealed class EntryLabelLink
    {
        public long EntryId { get; init; }
        public int LabelId { get; init; }
        public decimal ValueChange { get; init; }
    }

    private IQueryable<CashEntry> EntriesBetween(int userId, DateTime start, DateTime end, bool endInclusive)
    {
        var startUtc = OwnerLedgerTimestamps.ToUtc(start);
        var endUtc = OwnerLedgerTimestamps.ToUtc(end);
        var entries = OwnerEntries(userId).Where(e => e.PostingDate >= startUtc);
        return endInclusive ? entries.Where(e => e.PostingDate <= endUtc) : entries.Where(e => e.PostingDate < endUtc);
    }

    private IQueryable<CashEntry> OwnerEntries(int userId) => context.CurrencyEntries.AsNoTracking().Where(e => e.UserId == userId);

    private static IQueryable<OwnerLedgerPosition> Positions(IQueryable<CashEntry> entries) =>
        entries.GroupBy(e => e.CurrencyId).Select(g => new OwnerLedgerPosition(
            g.Key, g.Sum(e => e.ValueChange), g.Max(e => e.PostingDate), g.Max(e => e.ValueChange > 0m ? (DateTime?)e.PostingDate : null)));

    private sealed class HistoryRow
    {
        public required CashEntry Entry { get; init; }
        public string? Currency { get; init; }
    }
}