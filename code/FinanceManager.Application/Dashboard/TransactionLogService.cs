using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using System.Runtime.CompilerServices;

namespace FinanceManager.Application.Dashboard;

public class TransactionLogService(ICashTransactionReader cash, IBondTransactionReader bonds,
    IInvestmentTransactionRepository investments, IDividendPaymentRepository dividends) : ITransactionLogService
{
    public async Task<bool> HasAny(int userId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // The probes share a scoped DbContext, so they run one after another and stop at the first hit.
        return await cash.HasAnyEntries(userId, cancellationToken)
            || await bonds.HasAnyEntries(userId, cancellationToken)
            || await investments.HasAnyByUser(userId, cancellationToken)
            || await dividends.HasPayments(userId, cancellationToken);
    }

    public async Task<TransactionLogItemsPage> GetItemsPage(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, 100);
        query = NormalizeAndValidate(query);

        var rows = await Read(userId, query, query.PageSize + 1, cancellationToken);
        var page = rows.Take(query.PageSize).ToList();
        TransactionLogCursor? next = null;
        if (rows.Count > page.Count)
        {
            var last = page[^1];
            next = new(last.Date, last.Kind, last.EntryId);
        }
        List<TransactionLogItem> items = [.. page.Select(row => row.Item)];
        return new(query.IncludeRunningTotals ? await WithRunningTotals(userId, items, cancellationToken) : items, next);
    }

    public IAsyncEnumerable<TransactionLogItem> StreamItems(int userId, TransactionLogQuery query, int maxItems, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
        if (query.IncludeRunningTotals)
            throw new ArgumentException("Streaming does not support running totals.", nameof(query));

        var normalized = NormalizeAndValidate(query);
        return StreamItemsCore(userId, normalized, maxItems, cancellationToken);
    }

    private async IAsyncEnumerable<TransactionLogItem> StreamItemsCore(
        int userId,
        TransactionLogQuery query,
        int maxItems,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var probe = BuildHistoryQuery(query, 1, TransactionKind.Cash);
        if (probe.End < probe.Start) yield break;

        List<KindStream> streams = [];
        if (IncludesKind(query, TransactionKind.Cash)) streams.Add(new(TransactionKind.Cash));
        if (IncludesKind(query, TransactionKind.Bond)) streams.Add(new(TransactionKind.Bond));
        if (IncludesKind(query, TransactionKind.Investment)) streams.Add(new(TransactionKind.Investment));
        if (IncludesKind(query, TransactionKind.Dividend)) streams.Add(new(TransactionKind.Dividend));

        var initialTake = Math.Min(query.PageSize, maxItems);
        // The streams share a scoped DbContext, so initial reads run sequentially.
        foreach (var stream in streams)
            await Refill(userId, query, stream, initialTake, cancellationToken);

        var yielded = 0;
        while (yielded < maxItems)
        {
            cancellationToken.ThrowIfCancellationRequested();

            KindStream? best = null;
            for (var i = 0; i < streams.Count; i++)
            {
                var stream = streams[i];
                if (stream.Index >= stream.Buffer.Count) continue;
                if (best is null || ComesBefore(stream.Buffer[stream.Index], best.Buffer[best.Index]))
                    best = stream;
            }

            if (best is null) yield break;

            var row = best.Buffer[best.Index++];
            var needsRefill = best.Index >= best.Buffer.Count;
            if (needsRefill) best.Buffer = [];

            yielded++;
            yield return row.Item;

            if (yielded >= maxItems) yield break;
            if (needsRefill && !best.Exhausted)
            {
                var take = Math.Min(ITransactionLogService.MaxBatchSize, maxItems - yielded);
                await Refill(userId, query, best, take, cancellationToken);
            }
        }
    }

    private async Task Refill(int userId, TransactionLogQuery query, KindStream stream, int take, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        OwnerHistoryQuery historyQuery;
        if (!stream.HasFetched)
        {
            historyQuery = BuildHistoryQuery(query, take, stream.Kind, includeDetails: true);
            stream.HasFetched = true;
        }
        else
        {
            var baseQuery = BuildHistoryQuery(query, take, includeDetails: true);
            var end = stream.NextBoundary!.Date < baseQuery.End ? stream.NextBoundary.Date : baseQuery.End;
            historyQuery = baseQuery with { End = end, Boundary = stream.NextBoundary };
        }

        List<LogRow> rows = await ReadKind(userId, stream.Kind, historyQuery, token);
        stream.Buffer = rows;
        stream.Index = 0;
        if (rows.Count < take)
        {
            stream.Exhausted = true;
        }
        else
        {
            var last = rows[^1];
            stream.NextBoundary = new OwnerHistoryBoundary(last.Date, last.EntryId, IncludeEqualId: false);
        }
    }

    private async Task<List<LogRow>> ReadKind(int userId, TransactionKind kind, OwnerHistoryQuery historyQuery, CancellationToken token)
    {
        List<LogRow> rows = [];
        switch (kind)
        {
            case TransactionKind.Cash:
                foreach (var e in await cash.GetHistory(userId, historyQuery, token))
                    rows.Add(new(TransactionKind.Cash, e.EntryId, e.PostingDate, new CurrencyTransactionLogItem(e)));
                break;
            case TransactionKind.Bond:
                foreach (var e in await bonds.GetHistory(userId, historyQuery, token))
                    rows.Add(new(TransactionKind.Bond, e.EntryId, e.PostingDate, new BondTransactionLogItem(e)));
                break;
            case TransactionKind.Investment:
                foreach (var t in await investments.GetHistoryByUser(userId, historyQuery, token))
                    rows.Add(new(TransactionKind.Investment, t.EntryId, t.PostingDate, new InvestmentTransactionLogItem(t)));
                break;
            case TransactionKind.Dividend:
                foreach (var p in await dividends.GetHistory(userId, historyQuery, token))
                    rows.Add(new(TransactionKind.Dividend, p.Id, p.PaymentDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), new DividendTransactionLogItem(p)));
                break;
        }

        return rows;
    }

    private static TransactionLogQuery NormalizeAndValidate(TransactionLogQuery query)
    {
        query = query with
        {
            Start = TransactionLogQuery.AsUtc(query.Start),
            End = TransactionLogQuery.AsUtc(query.End),
            Cursor = query.Cursor is TransactionLogCursor cursor ? cursor with { Date = TransactionLogQuery.AsUtc(cursor.Date) } : null
        };
        if (query.End < query.Start) throw new ArgumentException("End precedes start.", nameof(query));
        if (query.Cursor is TransactionLogCursor boundary && (!Enum.IsDefined(boundary.Kind) || boundary.EntryId <= 0))
            throw new ArgumentException("Invalid cursor.", nameof(query));
        return query;
    }

    private static bool ComesBefore(LogRow candidate, LogRow current) =>
        candidate.Date != current.Date
            ? candidate.Date > current.Date
            : candidate.EntryId != current.EntryId
                ? candidate.EntryId > current.EntryId
                : candidate.Kind < current.Kind;

    public async Task<List<TransactionRangeChange>> GetRangeChange(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var filter = BuildHistoryQuery(query);
        if (filter.End < filter.Start) throw new ArgumentException("End precedes start.", nameof(query));

        // The readers share a scoped DbContext, so they run one after another.
        List<TransactionRangeChange> lines = [];
        if (IncludesKind(query, TransactionKind.Cash))
            lines.AddRange((await cash.GetRangeTotals(userId, filter, cancellationToken)).Where(total => total.Count > 0)
                .OrderBy(total => total.Currency, StringComparer.Ordinal)
                .Select(total => new TransactionRangeChange(TransactionKind.Cash, total.Currency, total.Net, total.Count)));
        if (IncludesKind(query, TransactionKind.Bond))
        {
            // Units are units whatever the bond's currency, so every bond adds to one line.
            var bondTotals = (await bonds.GetRangeTotals(userId, filter, cancellationToken)).Where(total => total.Count > 0).ToList();
            if (bondTotals.Count > 0)
                lines.Add(new(TransactionKind.Bond, null, bondTotals.Sum(total => total.Net), bondTotals.Sum(total => total.Count)));
        }
        if (IncludesKind(query, TransactionKind.Investment))
            lines.AddRange((await investments.GetRangeTotalsByUser(userId, filter, cancellationToken)).Where(total => total.Count > 0)
                .OrderBy(total => total.Currency, StringComparer.Ordinal)
                .Select(total => new TransactionRangeChange(TransactionKind.Investment, total.Currency, total.Net, total.Count, total.UnpricedCount)));
        if (IncludesKind(query, TransactionKind.Dividend))
            lines.AddRange((await dividends.GetRangeTotals(userId, filter, cancellationToken)).Where(total => total.Count > 0)
                .OrderBy(total => total.Currency, StringComparer.Ordinal)
                .Select(total => new TransactionRangeChange(TransactionKind.Dividend, total.Currency, total.Net, total.Count)));
        return lines;
    }

    public async Task<List<DateOnly>> GetDays(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var filter = BuildHistoryQuery(query);
        if (filter.End < filter.Start) throw new ArgumentException("End precedes start.", nameof(query));

        // The readers share a scoped DbContext, so they run one after another.
        List<DateOnly> days = [];
        if (IncludesKind(query, TransactionKind.Cash))
            days.AddRange(await cash.GetDays(userId, filter, cancellationToken));
        if (IncludesKind(query, TransactionKind.Bond))
            days.AddRange(await bonds.GetDays(userId, filter, cancellationToken));
        if (IncludesKind(query, TransactionKind.Investment))
            days.AddRange(await investments.GetDaysByUser(userId, filter, cancellationToken));
        if (IncludesKind(query, TransactionKind.Dividend))
            days.AddRange(await dividends.GetDays(userId, filter, cancellationToken));
        return [.. days.Distinct().Order()];
    }

    public async Task<List<string>> GetCurrencies(int userId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // The streams share a scoped DbContext, so they run one after another.
        var codes = new List<string>();
        codes.AddRange(await cash.GetCurrencies(userId, cancellationToken));
        codes.AddRange(await bonds.GetCurrencies(userId, cancellationToken));
        codes.AddRange(await investments.GetCurrenciesByUser(userId, cancellationToken));
        codes.AddRange(await dividends.GetCurrencies(userId, cancellationToken));
        // Quote units such as GBX are a price convention, not something a user holds, so they are not offered.
        return [.. codes.Select(code => code.Trim().ToUpperInvariant())
            .Where(code => code.Length == 3 && code.All(char.IsAsciiLetter) && !DefaultCurrency.MinorQuoteUnits.ContainsKey(code))
            .Distinct().Order()];
    }

    public async Task<List<string>> GetLabelNames(int userId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        // The streams share a scoped DbContext, so they run one after another.
        var names = new List<string>();
        names.AddRange(await cash.GetLabelNames(userId, cancellationToken));
        names.AddRange(await bonds.GetLabelNames(userId, cancellationToken));
        names.AddRange(await investments.GetLabelNamesByUser(userId, cancellationToken));
        // Names compare case-insensitively everywhere the filter matches them, so "groceries" and "Groceries" are one option.
        return [.. names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<List<LogRow>> Read(int userId, TransactionLogQuery query, int take, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        token.ThrowIfCancellationRequested();
        var probe = BuildHistoryQuery(query, take, TransactionKind.Cash);
        if (probe.End < probe.Start) return [];
        OwnerHistoryQuery History(TransactionKind kind) => BuildHistoryQuery(query, take, kind, includeDetails: true);

        // The streams share a scoped DbContext and must finish buffering one at a time.
        List<LogRow> rows = [];
        if (IncludesKind(query, TransactionKind.Cash))
            rows.AddRange(await ReadKind(userId, TransactionKind.Cash, History(TransactionKind.Cash), token));
        if (IncludesKind(query, TransactionKind.Bond))
            rows.AddRange(await ReadKind(userId, TransactionKind.Bond, History(TransactionKind.Bond), token));
        if (IncludesKind(query, TransactionKind.Investment))
            rows.AddRange(await ReadKind(userId, TransactionKind.Investment, History(TransactionKind.Investment), token));
        if (IncludesKind(query, TransactionKind.Dividend))
            rows.AddRange(await ReadKind(userId, TransactionKind.Dividend, History(TransactionKind.Dividend), token));

        return [.. rows.OrderByDescending(r => r.Date).ThenByDescending(r => r.EntryId).ThenBy(r => r.Kind)];
    }

    internal static bool IncludesKind(TransactionLogQuery query, TransactionKind kind) =>
        query.Kinds is not { Count: > 0 } kinds || kinds.Contains(kind);

    // Shared filter projection so GetItemsPage (Read), GetRangeChange and the Top movers always forward the exact same filters to every reader.
    internal static OwnerHistoryQuery BuildHistoryQuery(TransactionLogQuery query, int take = 0,
        TransactionKind? kindForCursor = null, bool includeDetails = false)
    {
        var start = TransactionLogQuery.AsUtc(query.Start);
        var end = TransactionLogQuery.AsUtc(query.End);
        OwnerHistoryBoundary? boundary = null;
        if (query.Cursor is TransactionLogCursor cursor && kindForCursor is TransactionKind kind)
        {
            var cursorDate = TransactionLogQuery.AsUtc(cursor.Date);
            if (cursorDate < end) end = cursorDate;
            boundary = new(cursorDate, cursor.EntryId, kind > cursor.Kind);
        }
        return new(start, end, take, boundary, query.Currencies, query.Search, includeDetails, query.Direction, query.Labels);
    }

    // Each cash row carries its currency's pooled balance after it and each bond row its definition's pooled units, read for the returned
    // rows only. They are ledger totals, not sums of the listed rows, so filters, cursor pages and back-dated edits never skew them.
    private async Task<List<TransactionLogItem>> WithRunningTotals(int userId, List<TransactionLogItem> items, CancellationToken token)
    {
        long[] cashIds = [.. items.OfType<CurrencyTransactionLogItem>().Select(item => item.Entry.EntryId)];
        long[] bondIds = [.. items.OfType<BondTransactionLogItem>().Select(item => item.Entry.EntryId)];
        // The readers share a scoped DbContext, so they run one after another.
        var balances = cashIds.Length > 0 ? await cash.GetBalancesAfter(userId, cashIds, token) : null;
        var positions = bondIds.Length > 0 ? await bonds.GetPositionsAfter(userId, bondIds, token) : null;
        return [.. items.Select(item => item switch
        {
            CurrencyTransactionLogItem row when balances is not null && balances.TryGetValue(row.Entry.EntryId, out var balance)
                && balance.Matches(row.Entry.CurrencyId, row.Entry.PostingDate, row.Entry.ValueChange) =>
                row with { BalanceAfter = balance.Total },
            BondTransactionLogItem row when positions is not null && positions.TryGetValue(row.Entry.EntryId, out var position)
                && position.Matches(row.Entry.BondDetailsId, row.Entry.PostingDate, row.Entry.ValueChange) =>
                row with { PositionAfter = position.Total },
            _ => item
        })];
    }

    private sealed record LogRow(TransactionKind Kind, long EntryId, DateTime Date, TransactionLogItem Item);

    private sealed class KindStream(TransactionKind kind)
    {
        public TransactionKind Kind { get; } = kind;
        public List<LogRow> Buffer { get; set; } = [];
        public int Index { get; set; }
        public bool HasFetched { get; set; }
        public bool Exhausted { get; set; }
        public OwnerHistoryBoundary? NextBoundary { get; set; }
    }
}