using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Domain.Assets.Repositories;

public sealed record ExchangePriceActivity(string ExchangeMic, DateOnly Day, MarketDataProvider Provider);