using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Assets.Discovery;

public sealed class IncompleteAssetQueueService(
    IAssetRepository assets, IAssetListingRepository listings,
    IMarketDataSymbolRepository symbols, IEnumerable<IMarketDataSymbolResolver> resolvers, IMemoryCache cache)
{
    public Task<IncompleteAssetPage> GetAsync(int page, int pageSize, string? search, CancellationToken ct = default)
    {
        if (page < 1 || pageSize is < 1 or > 50 || page > int.MaxValue / pageSize)
            throw new ArgumentException("Page must be positive and page size must be between 1 and 50.");
        if (search?.Length > 200) throw new ArgumentException("Search must be 200 characters or fewer.");
        return assets.GetIncomplete(page, pageSize, search, DateTimeOffset.UtcNow.AddDays(-7), ct);
    }

    /// <summary>
    /// Checks a provider symbol for a recent positive price and saves it on the listing. When
    /// <paramref name="replaceSymbolId"/> names another source on the same listing, that source is disabled in the
    /// same write: primary moves to the new source and its quote history stays linked. Nothing is written before the check.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The listing, or the source to replace on it, does not exist.</exception>
    /// <exception cref="ArgumentException">The input is invalid, the symbol belongs to another listing, or no recent price was returned.</exception>
    public async Task<MarketDataSymbolDto> ValidateAndSaveSymbolAsync(long listingId, MarketDataSymbolDto draft, long? replaceSymbolId = null, CancellationToken ct = default)
    {
        var listing = await listings.Get(listingId, ct) ?? throw new KeyNotFoundException("Listing not found.");
        if (string.IsNullOrWhiteSpace(listing.ExchangeMic) || string.IsNullOrWhiteSpace(listing.TradingCurrency))
            throw new ArgumentException("Save the listing's venue and trading currency before validating symbols.");
        if (string.IsNullOrWhiteSpace(draft.Symbol) || draft.Symbol.Trim().Length > 64)
            throw new ArgumentException("Enter a provider symbol of at most 64 characters.");
        var resolver = resolvers.FirstOrDefault(x => x.Provider == draft.Provider)
            ?? throw new ArgumentException("This provider does not support recent-price validation.");
        var existing = await symbols.Get(draft.Provider, draft.Symbol.Trim(), ct);
        if (existing is not null && existing.AssetListingId != listingId)
            throw new ArgumentException("This provider symbol belongs to another listing. Open that listing to review the mapping.");
        // The replaced source must be on this listing, checked before any provider call. Saving the same source
        // again is not a replacement, so it becomes an ordinary save of that row.
        var replaced = replaceSymbolId is long replacedId
            ? await symbols.Get(replacedId, ct)
            : null;
        if (replaceSymbolId is not null && (replaced is null || replaced.AssetListingId != listingId))
            throw new KeyNotFoundException("The source to replace was not found on this listing. Refresh the queue and retry.");
        if (replaced is not null && existing?.Id == replaced.Id)
            replaced = null;
        var candidate = new Domain.Assets.Discovery.MarketDataSymbolResolution(draft.Provider, resolver.Priority,
            "candidate", draft.Symbol.Trim(), draft.ProviderExchangeCode, listing.TradingCurrency);
        bool valid;
        try { valid = await resolver.ValidateAsync(candidate, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { throw new ArgumentException("Provider validation failed or timed out. Nothing was saved; retry later."); }
        if (!valid) throw new ArgumentException("No positive recent price returned. Nothing was saved; check the symbol or retry later.");
        var entity = existing ?? new MarketDataSymbol { AssetListingId = listingId, Provider = draft.Provider, Symbol = candidate.Symbol! };
        // A database that ignores case finds the old row when only the casing was corrected.
        entity.Symbol = candidate.Symbol!;
        entity.IsEnabled = true;
        entity.Currency = listing.TradingCurrency;
        entity.ProviderExchangeCode = string.IsNullOrWhiteSpace(draft.ProviderExchangeCode) ? null : draft.ProviderExchangeCode.Trim();
        entity.ProviderInstrumentId = string.IsNullOrWhiteSpace(draft.ProviderInstrumentId) ? null : draft.ProviderInstrumentId.Trim();
        // A replaced primary hands primary to the new source unless another enabled primary already exists.
        var otherPrimaryExists = listing.MarketDataSymbols.Any(x => x.Id != entity.Id && x.Id != replaced?.Id && x.IsPrimary && x.IsEnabled);
        entity.IsPrimary = (existing is null || existing.IsPrimary || replaced?.IsPrimary == true) && !otherPrimaryExists;
        entity.LastValidatedAt = DateTimeOffset.UtcNow;
        entity.LastSuccessfulPriceFetchAt = entity.LastValidatedAt;
        entity.LastError = null;
        if (replaced is not null)
        {
            entity = await symbols.SaveReplacement(entity, replaced.Id, ct);
            ListingPriceVersion.Renew(cache, listingId);
        }
        else if (existing is null) await symbols.Add(entity, ct);
        else
        {
            if (!await symbols.Update(entity, ct))
                throw new KeyNotFoundException("The symbol was removed during validation. Refresh the queue and retry.");
            ListingPriceVersion.Renew(cache, listingId);
            if (!await symbols.RecordFetchResult(entity.Id, entity.LastValidatedAt, null, ct))
                throw new KeyNotFoundException("The symbol was removed during validation. Refresh the queue and retry.");
        }
        return entity.ToDto();
    }
}