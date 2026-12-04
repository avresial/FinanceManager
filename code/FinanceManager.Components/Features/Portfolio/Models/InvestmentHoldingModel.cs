using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Entities;
using System.Text.Json.Serialization;

namespace FinanceManager.Components.Features.Portfolio.Models;

public sealed record InvestmentHoldingModel(
    long ListingId,
    string Ticker,
    string ExchangeName,
    string Currency,
    decimal Quantity,
    decimal LatestPrice,
    decimal Value,
    AssetType AssetType = AssetType.Other, InvestmentHoldingValueBasis ValueBasis = InvestmentHoldingValueBasis.Market)
{
    [JsonIgnore]
    public bool IsPriced => ValueBasis == InvestmentHoldingValueBasis.Market;
}