using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Dtos;

public sealed record MissingPriceGroup(
    MissingPriceCause Cause,
    MarketDataProvider? Provider,
    string? ExchangeMic,
    IReadOnlyList<MissingPriceDay> Days);