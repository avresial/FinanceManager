using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>The asset and its listings as the add card holds them until creation succeeds.</summary>
public sealed class AssetAddDraft
{
    public AssetDto Details { get; init; } = new() { Type = AssetType.Other };
    public List<AssetAddListing> Listings { get; } = [];

    public IEnumerable<AssetAddListing> SelectedListings => Listings.Where(x => x.Selected);

    public static AssetAddDraft Blank()
    {
        var draft = new AssetAddDraft();
        draft.Listings.Add(new AssetAddListing(new AssetListingDto { IsActive = true, PriceMultiplier = 1m }) { Selected = true, Expanded = true });
        draft.EnsurePrimary();
        return draft;
    }

    public static AssetAddDraft FromExternal(AdminAssetDraftDto source, InstrumentDiscoveryResultDto chosen)
    {
        var draft = new AssetAddDraft { Details = source.Asset };
        foreach (var result in source.Listings)
        {
            var listing = ListingFrom(result);
            var item = new AssetAddListing(listing)
            {
                Selected = SameListing(result, chosen)
            };
            if (!string.IsNullOrWhiteSpace(result.ProviderSymbol) && result.Source is "AlphaVantage" or "Combined"
                && AssetAddValidator.MissingListingFields(listing).Count == 0)
            {
                listing.MarketDataSymbols.Add(new MarketDataSymbolDto
                {
                    Provider = MarketDataProvider.AlphaVantage,
                    Symbol = result.ProviderSymbol,
                    Currency = listing.TradingCurrency,
                    IsPrimary = true
                });
                item.SymbolIdentity = AssetAddNormalizer.ListingIdentity(listing);
            }
            draft.Listings.Add(item);
        }
        if (!draft.Listings.Any(x => x.Selected) && draft.Listings.Count > 0) draft.Listings[0].Selected = true;
        draft.EnsurePrimary();
        return draft;
    }

    public AssetDto ToDto()
    {
        var normalized = Details.ToNewEntity().ToDto();
        normalized.Listings = [.. SelectedListings.Select(x => AssetAddNormalizer.Listing(x.Listing))];
        return normalized;
    }

    /// <summary>Keeps exactly one primary among the selected listings: the first one already marked, else the first selected.</summary>
    public void EnsurePrimary()
    {
        var selected = SelectedListings.ToList();
        foreach (var unselected in Listings.Where(x => !x.Selected)) unselected.Listing.IsPrimaryListing = false;
        if (selected.Count == 0) return;
        var primary = selected.FirstOrDefault(x => x.Listing.IsPrimaryListing) ?? selected[0];
        foreach (var item in selected) item.Listing.IsPrimaryListing = ReferenceEquals(item, primary);
    }

    private static AssetListingDto ListingFrom(InstrumentDiscoveryResultDto source)
    {
        var listing = new AssetListingDto
        {
            Ticker = source.Ticker,
            ExchangeMic = source.ExchangeMic ?? string.Empty,
            ExchangeName = source.ExchangeName ?? source.ExchangeMic ?? string.Empty,
            ListingFigi = source.ListingFigi,
            IsActive = true,
            PriceMultiplier = 1m
        };
        AssetAddNormalizer.ApplyCurrency(listing, source.TradingCurrency);
        return listing;
    }

    private static bool SameListing(InstrumentDiscoveryResultDto a, InstrumentDiscoveryResultDto b) =>
        !string.IsNullOrWhiteSpace(a.ListingFigi) && a.ListingFigi == b.ListingFigi
        || a.Ticker == b.Ticker && a.ExchangeMic == b.ExchangeMic && a.TradingCurrency == b.TradingCurrency;
}