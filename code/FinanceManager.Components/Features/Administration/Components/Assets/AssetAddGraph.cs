using FinanceManager.Domain.Assets.Dtos;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

internal static class AssetAddGraph
{
    internal static bool Matches(AssetDto submitted, AssetDto saved) =>
        AssetFields(submitted).Equals(AssetFields(saved))
        && MultisetEquals(submitted.Listings, saved.Listings, ListingsMatch);

    private static bool ListingsMatch(AssetListingDto submitted, AssetListingDto saved) =>
        ListingFields(submitted).Equals(ListingFields(saved))
        && MultisetEquals(submitted.MarketDataSymbols, saved.MarketDataSymbols, (a, b) => SymbolFields(a).Equals(SymbolFields(b)));

    private static bool MultisetEquals<T>(List<T> submitted, List<T> saved, Func<T, T, bool> matches)
    {
        if (submitted.Count != saved.Count)
            return false;
        var remaining = saved.ToList();
        foreach (var value in submitted)
        {
            var match = remaining.FindIndex(candidate => matches(value, candidate));
            if (match < 0)
                return false;
            remaining.RemoveAt(match);
        }
        return true;
    }

    internal static object AssetFields(AssetDto dto)
    {
        var asset = dto.ToNewEntity();
        return new
        {
            asset.Name,
            asset.Type,
            asset.Isin,
            asset.ShareClassFigi,
            asset.CompositeFigi,
            asset.Issuer,
            asset.Domicile,
            asset.BaseCurrency,
            asset.DistributionPolicy,
            asset.BenchmarkIndex,
            asset.ReplicationMethod,
            asset.TotalExpenseRatio,
            asset.IsUcits,
            asset.InceptionDate
        };
    }

    internal static object ListingFields(AssetListingDto dto)
    {
        var listing = dto.ToNewEntity(0);
        return new
        {
            listing.Ticker,
            listing.ExchangeMic,
            listing.ExchangeName,
            Currency = AssetAddNormalizer.Currency(listing.TradingCurrency),
            listing.ListingFigi,
            listing.ExchangeInstrumentId,
            listing.IsPrimaryListing,
            listing.PriceMultiplier,
            listing.IsActive
        };
    }

    private static object SymbolFields(MarketDataSymbolDto dto)
    {
        var symbol = dto.ToNewEntity(0);
        return new
        {
            symbol.Provider,
            symbol.Symbol,
            symbol.ProviderExchangeCode,
            symbol.ProviderInstrumentId,
            Currency = AssetAddNormalizer.Currency(symbol.Currency),
            symbol.IsPrimary,
            symbol.IsEnabled
        };
    }
}