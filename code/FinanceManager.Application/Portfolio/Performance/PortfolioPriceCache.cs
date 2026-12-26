using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;

namespace FinanceManager.Application.Portfolio.Performance;

/// <summary>
/// Per-calculation memo of listing prices in one target currency, so a listing valued on the same
/// day by several steps (opening/ending value, FX intervals) is priced once.
/// </summary>
internal sealed class PortfolioPriceCache(IInvestmentPriceProvider investmentPriceProvider, Currency targetCurrency)
{
    private readonly Dictionary<(long ListingId, DateTime Date), decimal> _prices = [];

    public Currency TargetCurrency { get; } = targetCurrency;

    public async Task<decimal> GetAsync(long listingId, DateTime date, CancellationToken cancellationToken)
    {
        var key = (listingId, date.Date);
        if (_prices.TryGetValue(key, out var price))
            return price;

        price = await investmentPriceProvider.GetPricePerUnitAsync(
            listingId,
            TargetCurrency,
            DateTime.SpecifyKind(date.Date, DateTimeKind.Utc),
            cancellationToken);
        _prices[key] = price;
        return price;
    }

    /// <summary>Reads the stored prices of many days at once; the others are still priced one by one when asked for.</summary>
    public async Task PreloadAsync(IReadOnlyCollection<(long ListingId, DateTime Date)> requests, CancellationToken cancellationToken)
    {
        foreach (var (key, price) in await investmentPriceProvider.GetStoredPricesPerUnitAsync(requests, TargetCurrency, cancellationToken))
            _prices[key] = price;
    }

    /// <summary>Total value of the holdings on <paramref name="date"/>; incomplete when any held listing has no positive price.</summary>
    public async Task<(decimal Value, bool Complete)> GetHoldingsValueAsync(
        IReadOnlyDictionary<long, decimal> holdings,
        DateTime date,
        CancellationToken cancellationToken)
    {
        var (values, complete) = await GetHoldingValuesAsync(holdings, date, cancellationToken);
        return (values.Values.Sum(), complete);
    }

    /// <summary>Value of each holding on <paramref name="date"/>; empty and incomplete when any held listing has no positive price.</summary>
    public async Task<(IReadOnlyDictionary<long, decimal> Values, bool Complete)> GetHoldingValuesAsync(
        IReadOnlyDictionary<long, decimal> holdings,
        DateTime date,
        CancellationToken cancellationToken)
    {
        Dictionary<long, decimal> values = [];
        foreach (var (listingId, quantity) in holdings)
        {
            if (quantity == 0m) continue;

            var price = await GetAsync(listingId, date, cancellationToken);
            if (price <= 0m)
                return (new Dictionary<long, decimal>(), false);

            values[listingId] = quantity * price;
        }

        return (values, true);
    }
}