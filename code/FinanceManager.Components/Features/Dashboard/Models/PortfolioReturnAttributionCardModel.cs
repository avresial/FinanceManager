using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Components.Features.Dashboard.Models;

public sealed record PortfolioReturnAttributionCardModel(
    PortfolioReturnAttributionStatus Status,
    decimal? TotalChange,
    decimal? ExternalCashMovement,
    decimal? MarketEffect,
    decimal? FeeEffect,
    decimal? FxEffect,
    string? MissingBondNames = null)
{
    public bool IsAvailable => Status == PortfolioReturnAttributionStatus.Available
        && TotalChange.HasValue && ExternalCashMovement.HasValue && MarketEffect.HasValue
        && FeeEffect.HasValue && FxEffect.HasValue;

    public static PortfolioReturnAttributionCardModel FromResult(PortfolioReturnAttributionResult result) => new(
        result.Status, result.TotalChange, result.ExternalCashMovement, result.MarketEffect,
        result.FeeEffect, result.FxEffect,
        result.MissingBonds.Count == 0 ? null : string.Join(", ", result.MissingBonds));
}