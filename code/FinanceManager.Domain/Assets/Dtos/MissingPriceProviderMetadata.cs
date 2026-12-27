using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Dtos;

/// <summary>Non-secret configuration details needed before an administrator starts a missing-price fetch.</summary>
public sealed record MissingPriceProviderMetadata(
    MarketDataProvider Provider,
    int? DailyLimit,
    string? DailyLimitUnit,
    bool IsEnabled,
    bool HasApiKey);