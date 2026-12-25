using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Shared;
using Microsoft.Extensions.Caching.Memory;

namespace FinanceManager.Application.Assets.Pricing;

/// <summary>Saves and removes manual prices. They are kept beside the market prices of the same day and never replace them.</summary>
public class ManualPriceService(
    IAssetListingRepository listingRepository,
    IPriceQuoteRepository priceQuoteRepository,
    IMemoryCache cache,
    ICacheInvalidator cacheInvalidator)
{
    // Prices are stored with 18 digits, 8 of them decimals.
    private const decimal _tooLarge = 10_000_000_000m;
    private const int _decimals = 8;
    private static readonly DateOnly _firstDay = new(1900, 1, 1);

    /// <summary>Saves every row without a problem, replacing the manual price its listing already has on that day.</summary>
    /// <exception cref="Domain.Assets.Exceptions.AssetChangeRefusedException">Another request saved one of the days at the same moment. Nothing was saved.</exception>
    public async Task<ManualPricesResult> SaveAsync(IReadOnlyList<ManualPriceRow> rows, CancellationToken ct = default)
    {
        var listings = (await listingRepository.GetByIds([.. rows.Select(row => row.ListingId).Distinct()], ct)).ToDictionary(x => x.Id);

        List<RefusedManualPrice> refused = [];
        List<(int Index, ManualPriceRow Row, PriceQuote Quote)> valid = [];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var listing = listings.GetValueOrDefault(row.ListingId);
            if (FindProblem(row, listing) is (var reason, var message))
                refused.Add(new(i, row.ListingId, row.Day, reason, message));
            else
                valid.Add((i, row, ToQuote(row, listing!)));
        }

        // Nothing tells which of two prices for the same day is right, so neither is saved.
        List<PriceQuote> quotes = [];
        foreach (var sameDay in valid.GroupBy(x => (x.Row.ListingId, x.Row.Day)))
        {
            if (sameDay.Count() == 1)
                quotes.Add(sameDay.First().Quote);
            else
                refused.AddRange(sameDay.Select(x => new RefusedManualPrice(x.Index, x.Row.ListingId, x.Row.Day,
                    ManualPriceRefusal.Duplicate, "The request has more than one price for this listing and day.")));
        }

        if (quotes.Count > 0)
        {
            await priceQuoteRepository.UpsertRange(quotes, ct);
            await ForgetCachedValuesAsync(quotes.Select(quote => quote.AssetListingId).Distinct());
        }

        return new(quotes.Count, [.. refused.OrderBy(x => x.Row)]);
    }

    /// <summary>Removes the manual price of a day. Returns <c>false</c> when there is none.</summary>
    /// <exception cref="Domain.Assets.Exceptions.AssetChangeRefusedException">The removal collided with another change.</exception>
    public async Task<bool> RemoveAsync(long listingId, DateOnly day, CancellationToken ct = default)
    {
        if (!await priceQuoteRepository.DeleteManual(listingId, day, ct)) return false;

        await ForgetCachedValuesAsync([listingId]);
        return true;
    }

    private static (ManualPriceRefusal Reason, string Message)? FindProblem(ManualPriceRow row, AssetListing? listing)
    {
        if (row.Price <= 0m) return (ManualPriceRefusal.InvalidPrice, "Price must be greater than zero.");
        if (row.Price >= _tooLarge) return (ManualPriceRefusal.InvalidPrice, "Price is too large.");
        if (row.Day > DateOnly.FromDateTime(DateTime.UtcNow)) return (ManualPriceRefusal.InvalidDay, "Price date cannot be in the future.");
        if (row.Day < _firstDay) return (ManualPriceRefusal.InvalidDay, "Price date is missing or too far in the past.");
        // A weekend is valued at Friday's close, so a price of its own would not count.
        if (!MarketCalendar.IsMarketDay(row.Day.ToDateTime(TimeOnly.MinValue)))
            return (ManualPriceRefusal.InvalidDay, "Price date cannot be on a weekend.");
        if (listing is null) return (ManualPriceRefusal.UnknownListing, "Listing not found.");
        if (string.IsNullOrWhiteSpace(listing.TradingCurrency))
            return (ManualPriceRefusal.ListingWithoutCurrency, "Set the listing trading currency before adding a manual price.");
        if (!string.IsNullOrWhiteSpace(row.Currency) && !string.Equals(row.Currency.Trim(), listing.TradingCurrency, StringComparison.OrdinalIgnoreCase))
            return (ManualPriceRefusal.WrongCurrency, $"The listing trades in {listing.TradingCurrency}.");
        return StoredPrice(row, listing) is <= 0m or >= _tooLarge
            ? (ManualPriceRefusal.InvalidPrice, "Price is too small or too large to be saved.")
            : null;
    }

    private static decimal StoredPrice(ManualPriceRow row, AssetListing listing) => Math.Round(row.Price * listing.PriceMultiplier, _decimals);

    // The same scale as a market price (GBX → GBP), so both can stand in for each other.
    private static PriceQuote ToQuote(ManualPriceRow row, AssetListing listing) => new()
    {
        AssetListingId = listing.Id,
        Provider = MarketDataProvider.Manual,
        QuoteType = PriceQuoteType.Manual,
        Price = StoredPrice(row, listing),
        Currency = PriceQuoteNormalizer.NormalizedCurrencyName(listing.TradingCurrency!, listing.PriceMultiplier),
        PriceTime = PriceQuoteCoverage.DayStart(row.Day.ToDateTime(TimeOnly.MinValue)),
        RawPrice = row.Price,
        RawCurrency = listing.TradingCurrency,
        FetchedAt = DateTimeOffset.UtcNow
    };

    // The price is saved by now, so a caller that gave up must not leave old values behind.
    private async Task ForgetCachedValuesAsync(IEnumerable<long> listingIds)
    {
        foreach (var listingId in listingIds)
            ListingPriceVersion.Renew(cache, listingId);
        await cacheInvalidator.InvalidateAllDashboards(CancellationToken.None);
    }
}