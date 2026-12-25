namespace FinanceManager.Domain.Assets.Exceptions;

/// <summary>
/// Thrown when an asset, listing or price source is still referenced by history that must be kept.
/// The API maps it to 409 with a stable <see cref="Reason"/>; unrelated database failures are not wrapped.
/// </summary>
public class AssetReferenceConflictException(AssetReferenceConflictReason reason)
    : InvalidOperationException(MessageFor(reason))
{
    public AssetReferenceConflictReason Reason { get; } = reason;

    private static string MessageFor(AssetReferenceConflictReason reason) => reason switch
    {
        AssetReferenceConflictReason.Transactions => "Investment transactions use this listing. Keep the listing or remove its trades first.",
        AssetReferenceConflictReason.Dividends => "Dividend payments use this listing. Keep the listing or remove its dividends first.",
        AssetReferenceConflictReason.SavedPrices => "Saved prices still use this price source. Switch the source off instead of deleting it.",
        AssetReferenceConflictReason.LastListing => "An asset needs at least one listing. Add another listing first, or delete the asset.",
        AssetReferenceConflictReason.HasListings => "The asset has listings. Confirm that they are deleted too.",
        _ => "The record is still in use.",
    };
}