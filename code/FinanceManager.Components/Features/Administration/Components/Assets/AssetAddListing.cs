using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Dtos;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>
/// One listing in the add card: the values under review plus UI state. <see cref="Selected"/> is the multi-select
/// choice; an unselected listing stays in the draft so Undo can restore it with the values it had.
/// </summary>
public sealed class AssetAddListing(AssetListingDto listing)
{
    public Guid Key { get; } = Guid.NewGuid();
    public AssetListingDto Listing { get; } = listing;
    public bool Selected { get; set; }
    public bool Expanded { get; set; }

    /// <summary>Price-source suggestions from the last lookup. Cleared when the listing identity changes.</summary>
    public List<MarketDataSymbolResolution> Suggestions { get; } = [];

    /// <summary>Listing identity the current symbol or suggestions were produced for.</summary>
    public string? SymbolIdentity { get; set; }

    public string? SymbolError { get; set; }

    public bool HasSource => Listing.MarketDataSymbols.Count > 0;

    public string Label
    {
        get
        {
            var text = string.Join(" · ", new[] { Listing.Ticker, Listing.ExchangeMic, Listing.TradingCurrency }
                .Where(x => !string.IsNullOrWhiteSpace(x)));
            return text.Length == 0 ? "New listing" : text;
        }
    }

    public void ClearSymbols()
    {
        Listing.MarketDataSymbols.Clear();
        Suggestions.Clear();
        SymbolIdentity = null;
        SymbolError = null;
    }
}