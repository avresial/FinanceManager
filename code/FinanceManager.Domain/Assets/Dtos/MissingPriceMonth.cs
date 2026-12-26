using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Dtos;

public sealed record MissingPriceMonth(
    IReadOnlyList<MissingPriceGroup> Groups,
    IReadOnlyList<MissingPriceListing> Listings,
    IReadOnlyList<ExchangePriceClosure> Closures,
    IReadOnlyList<AcceptedPriceDay> AcceptedDays);