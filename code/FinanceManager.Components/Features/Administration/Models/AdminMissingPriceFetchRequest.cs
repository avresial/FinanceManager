using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Components.Features.Administration.Models;

public sealed record AdminMissingPriceFetchRequest(
    DateOnly Month,
    MarketDataProvider Provider,
    IReadOnlyList<long> ListingIds,
    IReadOnlyList<DateOnly>? Days = null);