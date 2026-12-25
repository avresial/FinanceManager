namespace FinanceManager.Domain.Assets.Exceptions;

/// <summary>Why an asset, listing or price source cannot be removed as requested.</summary>
public enum AssetReferenceConflictReason
{
    /// <summary>Investment trades reference the listing, even if the position was later sold out.</summary>
    Transactions,

    /// <summary>Dividend payments reference the listing.</summary>
    Dividends,

    /// <summary>Saved price quotes on another listing still reference the price source.</summary>
    SavedPrices,

    /// <summary>The listing is the asset's only one. An asset keeps at least one listing; delete the asset instead.</summary>
    LastListing,

    /// <summary>The asset was to be deleted only while it has no listings, and it has one.</summary>
    HasListings,
}