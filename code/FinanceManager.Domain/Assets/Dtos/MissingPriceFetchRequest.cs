using FinanceManager.Domain.Assets.Entities;
using System.Text.Json.Serialization;

namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Asks one source again for the missing days of up to 5,000 listings in one month.</summary>
/// <param name="Month">The first day of the month.</param>
/// <param name="Days">Limits the run to these days of the month; null means every missing day.</param>
/// <param name="SourceGroup">Limits the run to gaps attributed to this source in the monthly report.</param>
public sealed record MissingPriceFetchRequest(
    [property: JsonRequired] DateOnly Month,
    [property: JsonRequired] MarketDataProvider Provider,
    IReadOnlyList<long> ListingIds,
    IReadOnlyList<DateOnly>? Days = null,
    MarketDataProvider? SourceGroup = null)
{
    public const int MaxListings = 5_000;
}