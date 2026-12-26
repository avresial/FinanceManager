using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Dtos;

public sealed record MissingPriceListing(
    long ListingId, string Name, string Ticker, string? ExchangeMic, string ExchangeName, string? TradingCurrency,
    IReadOnlyList<MarketDataProvider> Providers);