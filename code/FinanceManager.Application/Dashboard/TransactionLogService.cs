using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;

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

    public async Task<List<TransactionLogEntryDto>> GetLastTransactions(int userId, int count, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 100);
        var rows = await Read(userId, null, count, cancellationToken);
        return [.. rows.Take(count).Select(row => row.Summary)];
    }

    public async Task<TransactionLogItemsPage> GetItemsPage(int userId, TransactionLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, 100);
        query = query with
        {
            Start = TransactionLogQuery.AsUtc(query.Start),
            End = TransactionLogQuery.AsUtc(query.End),
            Cursor = query.Cursor is TransactionLogCursor cursor ? cursor with { Date = TransactionLogQuery.AsUtc(cursor.Date) } : null
        };
        if (query.End < query.Start) throw new ArgumentException("End precedes start.", nameof(query));
        if (query.Cursor is TransactionLogCursor boundary && (!Enum.IsDefined(boundary.Kind) || boundary.EntryId <= 0))
            throw new ArgumentException("Invalid cursor.", nameof(query));

        var rows = await Read(userId, query, query.PageSize + 1, cancellationToken);
        var page = rows.Take(query.PageSize).ToList();
        TransactionLogCursor? next = null;
        if (rows.Count > page.Count)
        {
            var last = page[^1].Summary;
            next = new(last.Date, last.Kind, last.EntryId);
        }
        List<TransactionLogItem> items = [.. page.Select(row => row.Item)];
        return new(query.IncludeRunningTotals ? await WithRunningTotals(userId, items, cancellationToken) : items, next);
    }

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

    private async Task<List<LogRow>> Read(int userId, TransactionLogQuery? query, int take, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        token.ThrowIfCancellationRequested();
        var probe = BuildHistoryQuery(query, take, TransactionKind.Cash, includeDetails: false);
        if (probe.End < probe.Start) return [];
        // The dashboard summary needs a cash entry's first label as its caption; only the full list loads the heavier investment details.
        OwnerHistoryQuery History(TransactionKind kind) => BuildHistoryQuery(query, take, kind, includeDetails: query is not null || kind == TransactionKind.Cash);

        // The streams share a scoped DbContext and must finish buffering one at a time.
        List<LogRow> rows = [];
        if (IncludesKind(query, TransactionKind.Cash))
            foreach (var e in await cash.GetHistory(userId, History(TransactionKind.Cash), token))
                rows.Add(new(new(TransactionKind.Cash, e.EntryId, e.PostingDate, e.ValueChange,
                    string.IsNullOrWhiteSpace(e.Description) ? e.ContractorDetails ?? string.Empty : e.Description, e.Currency,
                    e.Labels.FirstOrDefault()?.Name),
                    new CurrencyTransactionLogItem(e)));
        if (IncludesKind(query, TransactionKind.Bond))
            foreach (var e in await bonds.GetHistory(userId, History(TransactionKind.Bond), token))
                rows.Add(new(new(TransactionKind.Bond, e.EntryId, e.PostingDate, e.ValueChange,
                    string.IsNullOrWhiteSpace(e.Description) ? (string.IsNullOrWhiteSpace(e.BondName) ? "Bond" : e.BondName) : e.Description, "units", e.BondName),
                    new BondTransactionLogItem(e)));
        if (IncludesKind(query, TransactionKind.Investment))
            foreach (var t in await investments.GetHistoryByUser(userId, History(TransactionKind.Investment), token))
                rows.Add(new(new(TransactionKind.Investment, t.EntryId, t.PostingDate, t.SignedQuantity * t.UnitPrice,
                    $"{t.Type} {t.Quantity:0.####} {t.AssetListing?.Ticker}".TrimEnd(), t.Currency, t.AssetListing?.Ticker), new InvestmentTransactionLogItem(t)));
        if (IncludesKind(query, TransactionKind.Dividend))
            foreach (var p in await dividends.GetHistory(userId, History(TransactionKind.Dividend), token))
                rows.Add(new(new(TransactionKind.Dividend, p.Id, p.PaymentDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), p.Amount,
                    $"Dividend {p.Ticker}", p.Currency, string.IsNullOrWhiteSpace(p.HoldingName) ? p.Ticker : p.HoldingName),
                    new DividendTransactionLogItem(p)));

        return [.. rows.OrderByDescending(r => r.Summary.Date).ThenByDescending(r => r.Summary.EntryId).ThenBy(r => r.Summary.Kind)];
    }

    internal static bool IncludesKind(TransactionLogQuery? query, TransactionKind kind) =>
        query?.Kinds is not { Count: > 0 } kinds || kinds.Contains(kind);

    // Shared filter projection so GetItemsPage (Read), GetRangeChange and the Top movers always forward the exact same filters to every reader.
    internal static OwnerHistoryQuery BuildHistoryQuery(TransactionLogQuery? query, int take = 0,
        TransactionKind? kindForCursor = null, bool includeDetails = false)
    {
        var start = query is not null ? TransactionLogQuery.AsUtc(query.Start) : (DateTime?)null;
        var end = query is not null ? TransactionLogQuery.AsUtc(query.End) : (DateTime?)null;
        OwnerHistoryBoundary? boundary = null;
        if (query?.Cursor is TransactionLogCursor cursor && kindForCursor is TransactionKind kind)
        {
            var cursorDate = TransactionLogQuery.AsUtc(cursor.Date);
            if (cursorDate < end) end = cursorDate;
            boundary = new(cursorDate, cursor.EntryId, kind > cursor.Kind);
        }
        return new(start, end, take, boundary, query?.Currencies, query?.Search, includeDetails, query?.Direction, query?.Labels);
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
            CurrencyTransactionLogItem row when balances is not null && balances.TryGetValue(row.Entry.EntryId, out var balance) => row with { BalanceAfter = balance },
            BondTransactionLogItem row when positions is not null && positions.TryGetValue(row.Entry.EntryId, out var position) => row with { PositionAfter = position },
            _ => item
        })];
    }

    private sealed record LogRow(TransactionLogEntryDto Summary, TransactionLogItem Item);
}