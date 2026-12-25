using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Exceptions;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Assets.Repositories;

public class MarketDataSymbolRepository(AppDbContext context) : IMarketDataSymbolRepository
{
    public Task<MarketDataSymbol?> Get(long id, CancellationToken cancellationToken = default) =>
        context.MarketDataSymbols.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<MarketDataSymbol>> GetByListing(long assetListingId, CancellationToken cancellationToken = default) =>
        await context.MarketDataSymbols.AsNoTracking()
            .Where(x => x.AssetListingId == assetListingId)
            .ToListAsync(cancellationToken);

    public Task<MarketDataSymbol?> Get(MarketDataProvider provider, string symbol, CancellationToken cancellationToken = default) =>
        context.MarketDataSymbols.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Provider == provider && x.Symbol == symbol, cancellationToken);

    public async Task<MarketDataSymbol> Add(MarketDataSymbol symbol, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (symbol.CreatedAt == default) symbol.CreatedAt = now;
        symbol.UpdatedAt = now;

        context.MarketDataSymbols.Add(symbol);
        await context.SaveChangesAsync(cancellationToken);
        return symbol;
    }

    public async Task<MarketDataSymbol> Upsert(MarketDataSymbol symbol, CancellationToken cancellationToken = default)
    {
        var existing = await context.MarketDataSymbols.FirstOrDefaultAsync(
            x => x.Provider == symbol.Provider && x.Symbol == symbol.Symbol, cancellationToken);

        if (existing is not null)
        {
            existing.AssetListingId = symbol.AssetListingId;
            existing.ProviderExchangeCode = symbol.ProviderExchangeCode;
            existing.ProviderInstrumentId = symbol.ProviderInstrumentId;
            existing.Currency = symbol.Currency;
            existing.IsPrimary = symbol.IsPrimary;
            existing.IsEnabled = symbol.IsEnabled;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            ForgetAskedPricesOfAnotherSource(existing);
            await context.SaveChangesAsync(cancellationToken);
            return existing;
        }

        try
        {
            return await Add(symbol, cancellationToken);
        }
        catch (DbUpdateException)
        {
            context.Entry(symbol).State = EntityState.Detached;
            var concurrent = await context.MarketDataSymbols.FirstOrDefaultAsync(
                x => x.Provider == symbol.Provider && x.Symbol == symbol.Symbol,
                cancellationToken);
            if (concurrent is null) throw;
            return concurrent;
        }
    }

    public async Task<bool> RecordFetchResult(long id, DateTimeOffset? lastSuccessfulPriceFetchAt, string? lastError, DateOnly? pricesAskedFrom, CancellationToken cancellationToken = default)
    {
        var symbol = await context.MarketDataSymbols.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (symbol is null) return false;

        if (lastSuccessfulPriceFetchAt is DateTimeOffset success)
        {
            symbol.LastSuccessfulPriceFetchAt = success;
            symbol.LastValidatedAt = success;
            if (pricesAskedFrom is DateOnly from)
            {
                symbol.PricesAskedFrom = from;
                symbol.PricesAskedAt = success;
            }
        }
        symbol.LastError = lastError;
        symbol.UpdatedAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Update(MarketDataSymbol symbol, CancellationToken cancellationToken = default)
    {
        var existing = await context.MarketDataSymbols.FirstOrDefaultAsync(x => x.Id == symbol.Id, cancellationToken);
        if (existing is null) return false;

        existing.Provider = symbol.Provider;
        existing.Symbol = symbol.Symbol;
        existing.ProviderExchangeCode = symbol.ProviderExchangeCode;
        existing.ProviderInstrumentId = symbol.ProviderInstrumentId;
        existing.Currency = symbol.Currency;
        existing.IsPrimary = symbol.IsPrimary;
        existing.IsEnabled = symbol.IsEnabled;
        existing.LastValidatedAt = symbol.LastValidatedAt;
        existing.LastError = symbol.LastError;
        ForgetAskedPricesOfAnotherSource(existing);
        existing.UpdatedAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    // An earlier answer or failure says nothing about another provider, symbol or listing, and prices that were
    // refused for their currency can fit after a correction.
    // All are always written: a fetch can have stored a period after this row was read.
    private void ForgetAskedPricesOfAnotherSource(MarketDataSymbol symbol)
    {
        var entry = context.Entry(symbol);
        if (!entry.Property(x => x.Provider).IsModified
            && !entry.Property(x => x.Symbol).IsModified
            && !entry.Property(x => x.Currency).IsModified
            && !entry.Property(x => x.AssetListingId).IsModified)
            return;

        symbol.LastError = null;
        symbol.PricesAskedFrom = null;
        symbol.PricesAskedAt = null;
        entry.Property(x => x.LastError).IsModified = true;
        entry.Property(x => x.PricesAskedFrom).IsModified = true;
        entry.Property(x => x.PricesAskedAt).IsModified = true;
    }

    public async Task<bool> Delete(long id, CancellationToken cancellationToken = default)
    {
        var entity = await context.MarketDataSymbols.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null) return false;

        // Any quote that references the source keeps it, because a quote's own listing is not removed here.
        await AssetReferenceGuard.EnsureNoQuotesOutside(context, [id], [], cancellationToken);

        context.MarketDataSymbols.Remove(entity);
        await AssetReferenceGuard.SaveRemovalAsync(context, cancellationToken);
        return true;
    }

    public Task<MarketDataSymbol> SaveReplacement(MarketDataSymbol replacement, long replacedSymbolId, CancellationToken cancellationToken = default) => context.InOneStepAsync(async () =>
    {
        // Rows read before the price check can be out of date, and tracked ones would be returned as they were.
        context.ChangeTracker.Clear();
        var now = DateTimeOffset.UtcNow;
        var replaced = await context.MarketDataSymbols.FirstOrDefaultAsync(
                x => x.Id == replacedSymbolId && x.AssetListingId == replacement.AssetListingId,
                cancellationToken)
            ?? throw new KeyNotFoundException("The symbol to replace was not found on this listing. Refresh the queue and retry.");

        // The price was checked in the replacement's currency. If the listing has another one by now, that check says nothing.
        var currency = await context.AssetListings.Where(x => x.Id == replacement.AssetListingId).Select(x => x.TradingCurrency).SingleAsync(cancellationToken);
        if (currency != replacement.Currency)
            throw new AssetChangeRefusedException();

        MarketDataSymbol target;
        if (replacement.Id == 0)
        {
            replacement.CreatedAt = now;
            replacement.UpdatedAt = now;
            context.MarketDataSymbols.Add(replacement);
            target = replacement;
        }
        else
        {
            target = await context.MarketDataSymbols.FirstOrDefaultAsync(
                    x => x.Id == replacement.Id && x.AssetListingId == replacement.AssetListingId, cancellationToken)
                ?? throw new KeyNotFoundException("The symbol was removed during validation. Refresh the queue and retry.");
            target.Provider = replacement.Provider;
            target.Symbol = replacement.Symbol;
            target.ProviderExchangeCode = replacement.ProviderExchangeCode;
            target.ProviderInstrumentId = replacement.ProviderInstrumentId;
            target.Currency = replacement.Currency;
            target.IsPrimary |= replacement.IsPrimary;
            target.IsEnabled = replacement.IsEnabled;
            target.LastValidatedAt = replacement.LastValidatedAt;
            target.LastSuccessfulPriceFetchAt = replacement.LastSuccessfulPriceFetchAt;
            target.LastError = replacement.LastError;
            target.UpdatedAt = now;
            ForgetAskedPricesOfAnotherSource(target);
        }

        // The caller chose primary before its price check; another change may have moved it since.
        target.IsPrimary = (target.IsPrimary || replaced.IsPrimary) && !await context.MarketDataSymbols.AnyAsync(
            x => x.AssetListingId == target.AssetListingId && x.Id != target.Id && x.Id != replaced.Id && x.IsPrimary && x.IsEnabled,
            cancellationToken);

        // The replaced row is disabled, never deleted, so the quotes that reference it keep their history.
        if (replaced.Id != target.Id)
        {
            replaced.IsEnabled = false;
            replaced.IsPrimary = false;
            replaced.UpdatedAt = now;
        }

        await context.SaveChangesAsync(cancellationToken);
        return target;
    }, cancellationToken);
}