using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Shared;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Transactions;

namespace FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;

public class InvestmentTransactionRepository(AppDbContext context) : IInvestmentTransactionRepository
{
    private async Task<List<FinanceManager.Domain.Labels.Entities.FinancialLabel>> ResolveLabels(
        ICollection<FinanceManager.Domain.Labels.Entities.FinancialLabel> labels, CancellationToken cancellationToken)
    {
        if (labels.Count == 0) return [];

        var ids = labels.Select(x => x.Id).Distinct().ToArray();
        return await context.FinancialLabels.Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
    }

    public async Task<bool> HasAnyByUser(long userId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return await context.InvestmentTransactions.AnyAsync(x => x.UserId == userId, ct);
    }

    public Task<InvestmentTransaction?> Get(long id, CancellationToken cancellationToken = default) =>
        context.InvestmentTransactions
            .AsSplitQuery().Include(x => x.Labels)
            .Include(x => x.AssetListing)
            .ThenInclude(x => x.Asset)
            .Include(x => x.AssetListing)
            .ThenInclude(x => x.MarketDataSymbols)
            .FirstOrDefaultAsync(x => x.EntryId == id, cancellationToken);

    public async Task<IReadOnlyList<InvestmentTransaction>> GetByUserAndIds(
        long userId,
        IReadOnlyCollection<long> transactionIds,
        CancellationToken cancellationToken = default)
    {
        if (userId == 0 || transactionIds.Count == 0) return [];

        return await context.InvestmentTransactions.AsNoTracking()
            .Where(x => x.UserId == userId && transactionIds.Contains(x.EntryId))
            .OrderBy(x => x.PostingDate).ThenBy(x => x.EntryId)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<InvestmentTransaction>> GetByUser(long userId, DateOnly startDate, DateOnly endDate, CancellationToken cancellationToken = default) =>
        await OwnedTrades(userId, startDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), endDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
            .Include(x => x.AssetListing)
            .OrderBy(x => x.PostingDate).ThenBy(x => x.EntryId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<int, int>> GetCountPerUser(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        // Trades carry their owner as a long; ids are ints everywhere else, so the grouped keys narrow back safely.
        var owners = userIds.Where(id => id != 0).Select(id => (long)id).Distinct().ToList();
        if (owners.Count == 0) return new Dictionary<int, int>();

        var rows = await context.InvestmentTransactions.AsNoTracking()
            .Where(x => owners.Contains(x.UserId))
            .GroupBy(x => x.UserId)
            .Select(grouped => new { UserId = grouped.Key, Count = grouped.Count() })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(x => (int)x.UserId, x => x.Count);
    }

    private IQueryable<InvestmentTransaction> OwnedTrades(long userId, DateTime? start, DateTime? end)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        var trades = context.InvestmentTransactions.AsNoTracking().Where(x => x.UserId == userId);
        if (start.HasValue) trades = trades.Where(x => x.PostingDate >= start.Value);
        if (end.HasValue) trades = trades.Where(x => x.PostingDate <= end.Value);
        return trades;
    }

    public async Task<IReadOnlyList<InvestmentTransaction>> GetHistoryByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        if (query.Take <= 0) return [];
        var trades = await HistoryTrades(userId, query).OrderByDescending(x => x.PostingDate).ThenByDescending(x => x.EntryId).Take(query.Take).ToListAsync(ct);
        if (trades.Count == 0) return trades;

        // Load distinct listings once so a batch of trades shares each listing graph instead of duplicating it per row.
        var listingIds = trades.Select(x => x.AssetListingId).Distinct().ToArray();
        var listings = await context.AssetListings.AsNoTracking()
            .Where(l => listingIds.Contains(l.Id))
            .Include(l => l.Asset)
            .Include(l => l.MarketDataSymbols)
            .ToDictionaryAsync(l => l.Id, ct);

        var tradeIds = trades.Select(x => x.EntryId).ToArray();
        var labels = await OwnerEntryLabels.ReadByEntry(
            from link in context.Set<Dictionary<string, object>>("FinancialLabelInvestmentTransaction").AsNoTracking()
            where tradeIds.Contains(EF.Property<long>(link, "InvestmentTransactionEntryId"))
            join label in context.FinancialLabels.AsNoTracking() on EF.Property<int>(link, "LabelsId") equals label.Id
            join classification in context.FinancialLabelClassifications.AsNoTracking() on label.Id equals classification.LabelId into classifications
            from classification in classifications.DefaultIfEmpty()
            select new OwnerEntryLabels.Row
            {
                EntryId = EF.Property<long>(link, "InvestmentTransactionEntryId"),
                LabelId = label.Id,
                LabelName = label.Name,
                ClassificationId = classification != null ? classification.Id : null,
                ClassificationKind = classification != null ? classification.Kind : null,
                ClassificationValue = classification != null ? classification.Value : null
            },
            ct);

        foreach (var trade in trades)
        {
            if (listings.TryGetValue(trade.AssetListingId, out var listing))
                trade.AssetListing = listing;
            trade.Labels = labels.GetValueOrDefault(trade.EntryId) ?? [];
        }

        return trades;
    }

    public async Task<IReadOnlyList<OwnerRangeTotal>> GetRangeTotalsByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        // The cash impact: a sale brings in its gross value less the fee, a purchase costs its gross value plus the fee.
        // Unpriced trades (UnitPrice <= 0) contribute only their fee and are counted so the UI can flag an incomplete total.
        var totals = await HistoryTrades(userId, query with { Boundary = null }).GroupBy(x => x.Currency)
            .Select(g => new
            {
                Currency = g.Key,
                Net = g.Sum(x => x.Type == InvestmentTransactionType.Sell
                    ? x.Quantity * x.UnitPrice - (x.Fee ?? 0m)
                    : -(x.Quantity * x.UnitPrice + (x.Fee ?? 0m))),
                Count = g.Count(),
                UnpricedCount = g.Count(x => x.UnitPrice <= 0m)
            }).ToListAsync(ct);
        return [.. totals.Select(x => new OwnerRangeTotal(x.Currency, x.Net, x.Count, x.UnpricedCount))];
    }

    public async Task<IReadOnlyList<DateOnly>> GetDaysByUser(long userId, OwnerHistoryQuery query, CancellationToken ct = default)
    {
        var days = await HistoryTrades(userId, query with { Boundary = null }).Select(x => x.PostingDate.Date).Distinct().ToListAsync(ct);
        return [.. days.Select(DateOnly.FromDateTime)];
    }

    public async Task<IReadOnlyList<OwnerMover>> GetTopMoversByUser(long userId, OwnerHistoryQuery query, int take, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        // Ranked by cash impact, the figure GetRangeTotalsByUser sums. A trade with no price would rank by its fee alone, so it is left out;
        // GetRangeTotalsByUser counts those trades.
        var trades = HistoryTrades(userId, query with { Boundary = null }).Where(x => x.UnitPrice > 0m).Select(x => new TradeImpact
        {
            EntryId = x.EntryId,
            PostingDate = x.PostingDate,
            Currency = x.Currency,
            Type = x.Type,
            Ticker = x.AssetListing.Ticker,
            Impact = x.Type == InvestmentTransactionType.Sell
                ? x.Quantity * x.UnitPrice - (x.Fee ?? 0m)
                : -(x.Quantity * x.UnitPrice + (x.Fee ?? 0m))
        });
        // The caller converts each currency at one rate, which keeps its order, so only a currency's own largest trades can make the cut.
        var currencies = await trades.Select(x => x.Currency).Distinct().ToListAsync(ct);
        List<OwnerMover> movers = [];
        foreach (var currency in currencies)
        {
            var inCurrency = trades.Where(x => x.Currency == currency);
            // A trade's direction is its type, as in the feed's direction filter: a sale is only ever an inflow and a purchase an outflow.
            // A sale whose fee exceeds its value brought no cash in, so it ranks in neither list.
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Type == InvestmentTransactionType.Sell && x.Impact > 0).OrderByDescending(x => x.Impact), take, ct));
            movers.AddRange(await TopMovers(inCurrency.Where(x => x.Type == InvestmentTransactionType.Buy && x.Impact < 0).OrderBy(x => x.Impact), take, ct));
        }
        return movers;
    }

    private static async Task<List<OwnerMover>> TopMovers(IOrderedQueryable<TradeImpact> trades, int take, CancellationToken ct)
    {
        var picked = await trades.ThenByDescending(x => x.PostingDate).ThenByDescending(x => x.EntryId).Take(take).ToListAsync(ct);
        return [.. picked.Select(x => new OwnerMover(x.EntryId, x.PostingDate, x.Currency, x.Impact, x.Impact,
            x.Ticker, x.Type == InvestmentTransactionType.Sell ? "Sell" : "Buy"))];
    }

    private sealed class TradeImpact
    {
        public long EntryId { get; init; }
        public DateTime PostingDate { get; init; }
        public string Currency { get; init; } = string.Empty;
        public InvestmentTransactionType Type { get; init; }
        public string? Ticker { get; init; }
        public decimal Impact { get; init; }
    }

    // The owner's trades matching the history filters: range, cursor, direction, currency codes and a ticker or asset name search.
    private IQueryable<InvestmentTransaction> HistoryTrades(long userId, OwnerHistoryQuery query)
    {
        var trades = OwnedTrades(userId, query.Start, query.End);
        if (query.Boundary is OwnerHistoryBoundary cursor)
        {
            // Redundant next to the OR below, but lets the index start at the cursor instead of filtering every newer row.
            trades = trades.Where(x => x.PostingDate <= cursor.Date);
            trades = trades.Where(x => x.PostingDate < cursor.Date || x.PostingDate == cursor.Date &&
                (cursor.IncludeEqualId ? x.EntryId <= cursor.EntryId : x.EntryId < cursor.EntryId));
        }
        // A trade's direction is its cash effect: a sale brings cash in, a purchase takes it out.
        if (query.Direction == TransactionFlow.In) trades = trades.Where(x => x.Type == InvestmentTransactionType.Sell);
        else if (query.Direction == TransactionFlow.Out) trades = trades.Where(x => x.Type == InvestmentTransactionType.Buy);
        if (query.NormalizedCurrencies() is { Count: > 0 } currencies)
            trades = trades.Where(x => currencies.Contains(x.Currency.ToUpper()));
        if (query.NormalizedLabels() is { Count: > 0 } labelNames)
            trades = trades.Where(x => x.Labels.Any(l => labelNames.Contains(l.Name.Trim().ToUpper())));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToUpperInvariant();
            trades = trades.Where(x => x.AssetListing.Ticker.ToUpper().Contains(term) || x.AssetListing.Asset.Name.ToUpper().Contains(term) ||
                x.Labels.Any(l => l.Name.ToUpper().Contains(term)));
        }
        return trades;
    }

    public async Task<IReadOnlyList<string>> GetCurrenciesByUser(long userId, CancellationToken ct = default) =>
        await OwnedTrades(userId, null, null).Select(x => x.Currency).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<string>> GetLabelNamesByUser(long userId, CancellationToken ct = default) =>
        await OwnedTrades(userId, null, null).SelectMany(x => x.Labels).Select(l => l.Name).Distinct().ToListAsync(ct);

    public async Task<InvestmentTransaction> Add(InvestmentTransaction transaction, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (transaction.CreatedAt == default) transaction.CreatedAt = now;
        transaction.UpdatedAt = now;

        transaction.Labels = await ResolveLabels(transaction.Labels, cancellationToken);
        context.InvestmentTransactions.Add(transaction);
        await context.SaveChangesAsync(cancellationToken);
        return transaction;
    }

    public async Task Add(IReadOnlyCollection<InvestmentTransaction> transactions, CancellationToken cancellationToken = default)
    {
        if (transactions.Count == 0) return;

        var now = DateTimeOffset.UtcNow;
        var labelsById = (await ResolveLabels([.. transactions.SelectMany(x => x.Labels)], cancellationToken)).ToDictionary(x => x.Id);
        foreach (var transaction in transactions)
        {
            if (transaction.CreatedAt == default) transaction.CreatedAt = now;
            transaction.UpdatedAt = now;
            transaction.Labels = [.. transaction.Labels.Select(x => x.Id).Distinct().Where(labelsById.ContainsKey).Select(id => labelsById[id])];
        }

        context.InvestmentTransactions.AddRange(transactions);
        await context.SaveBatchAsync(cancellationToken);
    }

    public async Task<bool> Update(InvestmentTransaction transaction, CancellationToken cancellationToken = default)
    {
        var existing = await context.InvestmentTransactions.FirstOrDefaultAsync(x => x.EntryId == transaction.EntryId, cancellationToken);
        if (existing is null) return false;

        var entry = context.Entry(existing);
        await entry.Collection(x => x.Labels).LoadAsync(cancellationToken);
        existing.Labels = await ResolveLabels(transaction.Labels, cancellationToken);
        existing.UserId = entry.Property(x => x.UserId).OriginalValue;
        existing.AssetListingId = transaction.AssetListingId;
        existing.Type = transaction.Type;
        existing.Quantity = transaction.Quantity;
        existing.UnitPrice = transaction.UnitPrice;
        existing.Currency = transaction.Currency;
        existing.TradeDate = transaction.TradeDate;
        existing.Fee = transaction.Fee;
        existing.Description = transaction.Description;
        existing.UpdatedAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async IAsyncEnumerable<long> SetMissingUnitPrices(long userId,
        IReadOnlyList<(InvestmentTransaction Trade, decimal Price)> updates,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (updates.Count == 0) yield break;
        foreach (var update in updates)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(update.Price);

        // A failed statement aborts a PostgreSQL transaction. Never probe a batch in a caller's transaction.
        var canBatch = context.Database.IsNpgsql() && context.Database.CurrentTransaction is null && Transaction.Current is null;
        if (canBatch)
        {
            List<long>? saved = null;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                saved = await context.Database.SqlQuery<long>($"""
                    UPDATE "InvestmentTransactions" AS t
                    SET "UnitPrice" = u.price, "UpdatedAt" = {DateTimeOffset.UtcNow}
                    FROM unnest({updates.Select(x => x.Trade.EntryId).ToArray()},
                                {updates.Select(x => x.Trade.AssetListingId).ToArray()},
                                {updates.Select(x => x.Trade.Currency).ToArray()},
                                {updates.Select(x => x.Trade.PostingDate).ToArray()},
                                {updates.Select(x => x.Price).ToArray()}) AS u(id, listing, currency, posted, price)
                    WHERE t."Id" = u.id AND t."UserId" = {userId} AND t."UnitPrice" <= 0 AND round(u.price, 8) > 0
                      AND t."AssetListingId" = u.listing AND t."Currency" = u.currency AND t."PostingDate" = u.posted
                    RETURNING t."Id" AS "Value"
                    """).ToListAsync(CancellationToken.None); // Cancelling here could save prices without reporting them.
            }
            catch (PostgresException ex) when (IsInvalidPrice(ex) || ex.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                // A price that does not fit, or another page saving the same trades in a different order, rejected the entire
                // statement. Single updates below isolate the row and hold no locks between them.
            }

            if (saved is not null)
            {
                foreach (var id in saved) yield return id;
                yield break;
            }
        }

        foreach (var (trade, price) in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // UnitPrice is numeric(18,8). Avoid aborting an existing transaction on overflow.
            if (decimal.Round(price, 8, MidpointRounding.AwayFromZero) is 0m or >= 10_000_000_000m) continue;
            try
            {
                if (!await SetMissingUnitPrice(userId, trade, price, cancellationToken)) continue;
            }
            catch (PostgresException ex) when (canBatch && IsInvalidPrice(ex))
            {
                continue;
            }

            yield return trade.EntryId;
        }
    }

    private static bool IsInvalidPrice(PostgresException exception) =>
        exception.SqlState is PostgresErrorCodes.NumericValueOutOfRange or PostgresErrorCodes.CheckViolation;

    private async Task<bool> SetMissingUnitPrice(long userId, InvestmentTransaction readTrade, decimal unitPrice, CancellationToken cancellationToken)
    {
        var updatedAt = DateTimeOffset.UtcNow;
        // TradeDate is derived from the mapped PostingDate, so an unchanged PostingDate means the quoted date still holds.
        var (id, listingId, currency, postingDate) = (readTrade.EntryId, readTrade.AssetListingId, readTrade.Currency, readTrade.PostingDate);
        var unchanged = context.InvestmentTransactions.Where(x => x.EntryId == id && x.UserId == userId && x.UnitPrice <= 0m
            && x.AssetListingId == listingId && x.Currency == currency && x.PostingDate == postingDate);
        if (context.Database.IsRelational())
            return await unchanged.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.UnitPrice, unitPrice)
                .SetProperty(x => x.UpdatedAt, updatedAt), cancellationToken) == 1;

        // The in-memory test provider has no bulk update, so this path checks and saves in two steps.
        var stored = await unchanged.FirstOrDefaultAsync(cancellationToken);
        if (stored is null) return false;
        stored.UnitPrice = unitPrice;
        stored.UpdatedAt = updatedAt;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Delete(long id, CancellationToken cancellationToken = default)
    {
        var entity = await context.InvestmentTransactions.FirstOrDefaultAsync(x => x.EntryId == id, cancellationToken);
        if (entity is null) return false;

        context.InvestmentTransactions.Remove(entity);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<InvestmentHolding>> GetHoldingsByUserAsOf(long userId, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);

        var units = await context.InvestmentTransactions.AsNoTracking()
            .Where(x => x.UserId == userId && x.PostingDate <= asOf.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
            .GroupBy(x => x.AssetListingId)
            .Select(g => new
            {
                ListingId = g.Key,
                Units = g.Sum(t => t.Type == InvestmentTransactionType.Buy
                    ? t.Quantity
                    : t.Type == InvestmentTransactionType.Sell ? -t.Quantity : 0m)
            })
            .Where(x => x.Units != 0m)
            .OrderBy(x => x.ListingId)
            .ToListAsync(cancellationToken);
        if (units.Count == 0) return [];

        var ids = units.Select(x => x.ListingId).ToArray();
        var listings = await context.AssetListings.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Ticker, x.ExchangeName, x.Asset.Type })
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        return [.. units.Select(x => new InvestmentHolding(x.ListingId, listings[x.ListingId].Ticker, listings[x.ListingId].ExchangeName, listings[x.ListingId].Type, x.Units))];
    }

    public async Task<IInvestmentTransactionRepository.UserValuationInputs> GetValuationInputsByUser(
        long userId,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (startDate > endDate) return new IInvestmentTransactionRepository.UserValuationInputs([], []);

        var start = startDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = endDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var openingRows = await context.InvestmentTransactions.AsNoTracking()
            .Where(x => x.UserId == userId && x.PostingDate < start)
            .GroupBy(x => x.AssetListingId)
            .Select(g => new
            {
                AssetListingId = g.Key,
                Quantity = g.Sum(t => t.Type == InvestmentTransactionType.Buy
                    ? t.Quantity
                    : t.Type == InvestmentTransactionType.Sell ? -t.Quantity : 0m)
            })
            .Where(x => x.Quantity != 0m)
            .ToListAsync(cancellationToken);

        var tradeRows = await context.InvestmentTransactions.AsNoTracking()
            .Where(x => x.UserId == userId && x.PostingDate >= start && x.PostingDate <= end)
            .GroupBy(x => new { x.AssetListingId, x.PostingDate })
            .Select(g => new
            {
                g.Key.AssetListingId,
                g.Key.PostingDate,
                SignedQuantity = g.Sum(t => t.Type == InvestmentTransactionType.Buy
                    ? t.Quantity
                    : t.Type == InvestmentTransactionType.Sell ? -t.Quantity : 0m)
            })
            .Where(x => x.SignedQuantity != 0m)
            .ToListAsync(cancellationToken);

        return new IInvestmentTransactionRepository.UserValuationInputs(
            [.. openingRows.Select(x => new IInvestmentTransactionRepository.UserValuationOpeningPosition(x.AssetListingId, x.Quantity))],
            [.. tradeRows.Select(x => new IInvestmentTransactionRepository.UserValuationTradeInput(x.AssetListingId, DateOnly.FromDateTime(x.PostingDate), x.SignedQuantity))]);
    }

    public async Task<IReadOnlyList<IInvestmentTransactionRepository.UserCapitalFlowInput>> GetCapitalFlowInputsByUser(
        long userId,
        DateOnly toDate,
        CancellationToken cancellationToken = default)
    {
        if (userId == 0) return [];

        return await context.InvestmentTransactions.AsNoTracking()
            .Where(x => x.UserId == userId && x.PostingDate <= toDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
            .OrderBy(x => x.PostingDate).ThenBy(x => x.EntryId)
            .Select(x => new IInvestmentTransactionRepository.UserCapitalFlowInput(
                x.EntryId,
                x.AssetListingId,
                DateOnly.FromDateTime(x.PostingDate),
                x.Type,
                x.Quantity,
                x.UnitPrice,
                x.Fee,
                x.Currency))
            .ToListAsync(cancellationToken);
    }

    private IQueryable<InvestmentTransaction> LatestOwnerTrades(long userId, DateOnly asOf, IReadOnlyCollection<long> listingIds)
    {
        var trades = context.InvestmentTransactions.AsNoTracking();
        var end = asOf.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var ids = trades.Where(t => t.UserId == userId && t.PostingDate <= end && listingIds.Contains(t.AssetListingId))
            .GroupBy(t => t.AssetListingId)
            .Select(g => g.OrderByDescending(t => t.PostingDate).ThenByDescending(t => t.EntryId).Select(t => t.EntryId).First());
        return trades.Where(t => ids.Contains(t.EntryId));
    }

    public async Task<IReadOnlyList<IInvestmentTransactionRepository.ListingTradePrice>> GetLatestPricesByUserAsOf(
        long userId, DateOnly asOf, IReadOnlyCollection<long> listingIds, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (listingIds.Count == 0) return [];

        return await LatestOwnerTrades(userId, asOf, listingIds)
            .Select(t => new IInvestmentTransactionRepository.ListingTradePrice(t.AssetListingId, t.Currency, t.UnitPrice))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<InvestmentTransaction>> GetLatestUnpricedTradesByUserAsOf(
        long userId, DateOnly asOf, IReadOnlyCollection<long> listingIds, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        if (listingIds.Count == 0) return [];

        // Recovery saves the trade through Update, which also copies its labels.
        return await LatestOwnerTrades(userId, asOf, listingIds).Where(t => t.UnitPrice <= 0)
            .Include(t => t.Labels).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<long>> GetDistinctAssetListingIds(CancellationToken cancellationToken = default) =>
        await context.InvestmentTransactions.AsNoTracking()
            .Select(x => x.AssetListingId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

    public Task<(IReadOnlyList<InvestmentTransaction> Items, bool HasMore)> GetHistoryPageByUser(
        long userId,
        int pageSize,
        DateOnly? cursorTradeDate = null,
        long? cursorId = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        long? assetListingId = null,
        InvestmentTransactionType? type = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfZero(userId);
        return ReadHistoryPage(x => x.UserId == userId, pageSize, cursorTradeDate, cursorId, startDate, endDate, assetListingId, type, search, cancellationToken);
    }

    private async Task<(IReadOnlyList<InvestmentTransaction> Items, bool HasMore)> ReadHistoryPage(
        Expression<Func<InvestmentTransaction, bool>> scope,
        int pageSize,
        DateOnly? cursorTradeDate,
        long? cursorId,
        DateOnly? startDate,
        DateOnly? endDate,
        long? assetListingId,
        InvestmentTransactionType? type,
        string? search,
        CancellationToken cancellationToken)
    {
        if (pageSize <= 0) return ([], false);

        var query = context.InvestmentTransactions.AsNoTracking()
            .AsSplitQuery().Include(x => x.Labels)
            .Include(x => x.AssetListing)
            .ThenInclude(x => x.Asset)
            .Include(x => x.AssetListing)
            .ThenInclude(x => x.MarketDataSymbols)
            .Where(scope);

        if (cursorTradeDate.HasValue && cursorId.HasValue)
        {
            var cd = cursorTradeDate.Value;
            var cid = cursorId.Value;
            // Redundant next to the OR below, but lets the index start at the cursor instead of filtering every newer row.
            query = query.Where(x => x.PostingDate <= cd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.PostingDate < cd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) || (x.PostingDate == cd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) && x.EntryId < cid));
        }

        if (startDate.HasValue)
            query = query.Where(x => x.PostingDate >= startDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        if (endDate.HasValue)
            query = query.Where(x => x.PostingDate <= endDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        if (assetListingId.HasValue)
            query = query.Where(x => x.AssetListingId == assetListingId.Value);

        if (type.HasValue)
            query = query.Where(x => x.Type == type.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var escapedQuery = s.ToUpperInvariant()
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);
            var likePattern = $"%{escapedQuery}%";
            query = query.Where(x =>
                EF.Functions.Like(x.Description.ToUpper(), likePattern, "\\") ||
                EF.Functions.Like(x.Currency.ToUpper(), likePattern, "\\") ||
                EF.Functions.Like(x.AssetListing.Ticker.ToUpper(), likePattern, "\\") ||
                EF.Functions.Like(x.AssetListing.ExchangeName.ToUpper(), likePattern, "\\") ||
                EF.Functions.Like(x.AssetListing.Asset.Name.ToUpper(), likePattern, "\\") ||
                (x.AssetListing.Asset.Isin != null && EF.Functions.Like(x.AssetListing.Asset.Isin.ToUpper(), likePattern, "\\")));
        }

        var rows = await query
            .OrderByDescending(x => x.PostingDate)
            .ThenByDescending(x => x.EntryId)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var items = hasMore ? rows.Take(pageSize).ToList() : rows;
        return (items, hasMore);
    }
}