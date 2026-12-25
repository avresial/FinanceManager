using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Components.Features.Administration.Components.Assets;

/// <summary>
/// Trims and cases what an administrator typed so the submitted graph and the saved graph compare equal.
/// The "GBP." pence alias is stored as GBX because the stored currency is three characters; pence units
/// carry the 1/100 scale in the price multiplier.
/// </summary>
public static class AssetAddNormalizer
{
    private const string _penceAlias = "GBP.";
    private const string _penceCode = "GBX";
    private const decimal _penceMultiplier = 0.01m;

    public static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? Identifier(string? value) => Text(value)?.ToUpperInvariant();

    public static string Currency(string? value)
    {
        var code = value?.Trim() ?? string.Empty;
        return code.Equals(_penceAlias, StringComparison.OrdinalIgnoreCase) ? _penceCode : code.ToUpperInvariant();
    }

    public static bool IsPenceCurrency(string? code) =>
        !string.IsNullOrWhiteSpace(code) && DefaultCurrency.MinorQuoteUnits.ContainsKey(code.Trim());

    /// <summary>Sets the trading currency and the multiplier that goes with entering or leaving a pence unit.</summary>
    public static void ApplyCurrency(AssetListingDto listing, string? value)
    {
        var wasPence = IsPenceCurrency(listing.TradingCurrency);
        listing.TradingCurrency = Currency(value);
        if (IsPenceCurrency(listing.TradingCurrency)) listing.PriceMultiplier = _penceMultiplier;
        else if (wasPence) listing.PriceMultiplier = 1m;
    }

    /// <summary>Ticker, venue and currency: the uniqueness key the server also checks for listings.</summary>
    public static string ListingKey(AssetListingDto listing) =>
        string.Join("|", (listing.Ticker ?? string.Empty).Trim().ToUpperInvariant(),
            (listing.ExchangeMic ?? string.Empty).Trim().ToUpperInvariant(),
            Currency(listing.TradingCurrency));

    /// <summary>Fields whose change invalidates a price-source suggestion made for the listing.</summary>
    public static string ListingIdentity(AssetListingDto listing) =>
        string.Join("|", ListingKey(listing), (listing.ExchangeName ?? string.Empty).Trim(), Identifier(listing.ListingFigi) ?? string.Empty);

    /// <summary>A normalized copy ready to submit. The source is left as typed so the field keeps what the user wrote.</summary>
    public static AssetListingDto Listing(AssetListingDto source) => new()
    {
        Id = source.Id,
        AssetId = source.AssetId,
        Ticker = (source.Ticker ?? string.Empty).Trim(),
        ExchangeMic = (source.ExchangeMic ?? string.Empty).Trim().ToUpperInvariant(),
        ExchangeName = (source.ExchangeName ?? string.Empty).Trim(),
        TradingCurrency = Currency(source.TradingCurrency),
        ListingFigi = Identifier(source.ListingFigi),
        ExchangeInstrumentId = Text(source.ExchangeInstrumentId),
        IsPrimaryListing = source.IsPrimaryListing,
        PriceMultiplier = source.PriceMultiplier,
        IsActive = source.IsActive,
        MarketDataSymbols = [.. source.MarketDataSymbols.Select(Symbol)]
    };

    private static MarketDataSymbolDto Symbol(MarketDataSymbolDto source) => new()
    {
        Id = source.Id,
        AssetListingId = source.AssetListingId,
        Provider = source.Provider,
        Symbol = (source.Symbol ?? string.Empty).Trim(),
        ProviderExchangeCode = Text(source.ProviderExchangeCode),
        ProviderInstrumentId = Text(source.ProviderInstrumentId),
        Currency = Text(source.Currency) is null ? null : Currency(source.Currency),
        IsPrimary = source.IsPrimary,
        IsEnabled = source.IsEnabled
    };
}