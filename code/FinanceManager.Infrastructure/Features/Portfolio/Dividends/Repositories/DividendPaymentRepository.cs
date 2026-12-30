using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Portfolio.Dividends.Repositories;

public class DividendPaymentRepository(AppDbContext context) : IDividendPaymentRepository
{
    public Task<bool> HasPayments(int userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return Payments(userId).AnyAsync(ct);
    }

    public Task<DividendPayment?> Get(long id, CancellationToken ct = default) =>
        context.DividendPayments.FirstOrDefaultAsync(x => x.Id == id, ct);

    private IQueryable<DividendPayment> Payments(int userId) =>
        context.DividendPayments.Where(x => x.UserId == userId);

    private IQueryable<InvestmentTransaction> Trades(int userId) =>
        context.InvestmentTransactions.Where(x => x.UserId == userId);

    public async Task<IReadOnlyList<DividendDay>> GetDailyTotals(int userId, DateOnly start, DateOnly end, CancellationToken ct = default) =>
        await Payments(userId).Where(x => x.PaymentDate >= start && x.PaymentDate <= end)
            .GroupBy(x => new { x.PaymentDate, x.Currency })
            .Select(g => new DividendDay(g.Key.PaymentDate, g.Key.Currency, g.Sum(x => x.Amount), g.Count()))
            .ToListAsync(ct);

    public async Task<DividendPaymentPage> GetHistory(int userId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = Payments(userId).AsNoTracking();
        var count = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.PaymentDate).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new DividendPaymentDto(x.Id, x.AssetListingId, x.AssetListing.Asset.Name,
                x.AssetListing.Ticker, x.PaymentDate, x.Amount, x.Currency, x.Notes)).ToListAsync(ct);
        return new(items, count, page, pageSize);
    }

    public async Task<IReadOnlyList<DividendPaymentDto>> GetHistory(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (query.Take <= 0 || HistoryPayments(userId, query) is not IQueryable<DividendPayment> payments) return [];
        return await payments.OrderByDescending(x => x.PaymentDate).ThenByDescending(x => x.Id).Take(query.Take)
            .Select(x => new DividendPaymentDto(x.Id, x.AssetListingId, x.AssetListing.Asset.Name,
                x.AssetListing.Ticker, x.PaymentDate, x.Amount, x.Currency, x.Notes)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotals(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (HistoryPayments(userId, query with { Boundary = null }) is not IQueryable<DividendPayment> payments) return [];
        return await payments.GroupBy(x => x.Currency)
            .Select(g => new OwnerRangeTotal(g.Key, g.Sum(x => x.Amount), g.Count())).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DateOnly>> GetDays(int userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (HistoryPayments(userId, query with { Boundary = null }) is not IQueryable<DividendPayment> payments) return [];
        return await payments.Select(x => x.PaymentDate).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<OwnerMover>> GetTopMovers(int userId, OwnerHistoryQuery query, int take, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        if (HistoryPayments(userId, query with { Boundary = null }) is not IQueryable<DividendPayment> payments) return [];
        // The caller converts each currency at one rate, which keeps its order, so only a currency's own largest payments can make the cut.
        var currencies = await payments.Select(x => x.Currency).Distinct().ToListAsync(ct);
        List<OwnerMover> movers = [];
        foreach (var currency in currencies)
        {
            var picked = await payments.Where(x => x.Currency == currency && x.Amount > 0)
                .OrderByDescending(x => x.Amount).ThenByDescending(x => x.PaymentDate).ThenByDescending(x => x.Id).Take(take)
                .Select(x => new { x.Id, x.PaymentDate, x.Currency, x.Amount, HoldingName = x.AssetListing.Asset.Name, x.AssetListing.Ticker })
                .ToListAsync(ct);
            // The feed places a payment at UTC midnight of its payment date.
            movers.AddRange(picked.Select(x => new OwnerMover(x.Id, x.PaymentDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), x.Currency,
                x.Amount, x.Amount, string.IsNullOrWhiteSpace(x.HoldingName) ? x.Ticker : x.HoldingName, null)));
        }
        return movers;
    }

    // Shared filter path for GetHistory and GetRangeTotals. Return null for any filter a dividend can never match
    // (such as an empty date window, outflow-only, or labels) so both callers skip the query together.
    private IQueryable<DividendPayment>? HistoryPayments(int userId, OwnerHistoryQuery query)
    {
        // Dividend payments count as In and have no labels, so Out or any active label filter returns nothing.
        if (query.Direction == TransactionFlow.Out || query.NormalizedLabels().Count > 0) return null;
        // The feed places a payment at UTC midnight of its payment date, so each DateTime bound becomes a whole-day bound
        // on the date column: a bound later than midnight excludes that day's payment.
        if (query.Start is DateTime s && query.End is DateTime e)
        {
            var (firstDay, lastDay) = (DateOnly.FromDateTime(s), DateOnly.FromDateTime(e));
            if (s.TimeOfDay > TimeSpan.Zero ? firstDay >= lastDay : firstDay > lastDay) return null;
        }
        var payments = Payments(userId).AsNoTracking();
        if (query.Start is DateTime start)
        {
            var first = DateOnly.FromDateTime(start);
            payments = start.TimeOfDay > TimeSpan.Zero
                ? payments.Where(x => x.PaymentDate > first)
                : payments.Where(x => x.PaymentDate >= first);
        }
        if (query.End is DateTime end)
        {
            var last = DateOnly.FromDateTime(end);
            payments = payments.Where(x => x.PaymentDate <= last);
        }
        if (query.Boundary is OwnerHistoryBoundary cursor)
        {
            var day = DateOnly.FromDateTime(cursor.Date);
            if (cursor.Date.TimeOfDay > TimeSpan.Zero)
                payments = payments.Where(x => x.PaymentDate <= day);
            else if (cursor.IncludeEqualId)
                payments = payments.Where(x => x.PaymentDate < day || x.PaymentDate == day && x.Id <= cursor.EntryId);
            else
                payments = payments.Where(x => x.PaymentDate < day || x.PaymentDate == day && x.Id < cursor.EntryId);
        }
        if (query.NormalizedCurrencies() is { Count: > 0 } currencies)
            payments = payments.Where(x => currencies.Contains(x.Currency.ToUpper()));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToUpperInvariant();
            payments = payments.Where(x => x.AssetListing.Ticker.ToUpper().Contains(term) || x.AssetListing.Asset.Name.ToUpper().Contains(term)
                || x.Notes != null && x.Notes.ToUpper().Contains(term));
        }
        return payments;
    }

    public async Task<IReadOnlyList<string>> GetCurrencies(int userId, CancellationToken ct = default) =>
        await Payments(userId).Select(x => x.Currency).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<DividendHoldingOption>> GetHoldings(int userId, CancellationToken ct = default) =>
        await context.AssetListings.AsNoTracking()
            .Where(x => Trades(userId).Any(t => t.AssetListingId == x.Id)
                || Payments(userId).Any(p => p.AssetListingId == x.Id))
            .OrderBy(x => x.Asset.Name).ThenBy(x => x.Id)
            .Select(x => new DividendHoldingOption(x.Id, x.Asset.Name, x.Ticker, x.ExchangeMic, x.TradingCurrency)).ToListAsync(ct);

    public async Task<bool> HasHolding(int userId, long listingId, CancellationToken ct = default) =>
        await Trades(userId).AnyAsync(x => x.AssetListingId == listingId, ct)
        || await Payments(userId).AnyAsync(x => x.AssetListingId == listingId, ct);

    public async Task<DividendPayment> Add(DividendPayment payment, CancellationToken ct = default)
    {
        context.DividendPayments.Add(payment);
        await context.SaveChangesAsync(ct);
        return payment;
    }
    public async Task Save(CancellationToken ct = default) => await context.SaveChangesAsync(ct);
    public async Task Delete(DividendPayment payment, CancellationToken ct = default)
    {
        context.DividendPayments.Remove(payment);
        await context.SaveChangesAsync(ct);
    }
}