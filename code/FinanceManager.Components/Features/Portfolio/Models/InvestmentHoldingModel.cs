using FinanceManager.Domain.Assets.Entities;

namespace FinanceManager.Components.Features.Portfolio.Models;

public sealed record InvestmentHoldingModel(
    long ListingId,
    string Ticker,
    string ExchangeName,
    string Currency,
    decimal Quantity,
    decimal LatestPrice,
    decimal Value,
    AssetType AssetType = AssetType.Other, bool IsPriced = true);