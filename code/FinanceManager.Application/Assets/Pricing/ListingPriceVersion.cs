using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>
/// Part of the key of every cached value that depends on the saved prices of a listing. One price counts for many days,
/// currencies and users, so a change renews the version instead of looking for the keys. A value computed from the old
/// prices is saved under the old version, also when it is ready only after the change.
/// </summary>
internal static class ListingPriceVersion
{
    // Longer than any value that uses the version, which is kept for at most an hour.
    private static readonly MemoryCacheEntryOptions _options = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2),
        Priority = CacheItemPriority.NeverRemove
    };

    public static string Get(IMemoryCache cache, long listingId) => cache.Get<string>(Key(listingId)) ?? "0";

    public static void Renew(IMemoryCache cache, long listingId) => cache.Set(Key(listingId), Guid.NewGuid().ToString("N"), _options);

    private static string Key(long listingId) => $"LISTING_PRICE_VERSION_{listingId}";
}