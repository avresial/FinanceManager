namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <summary>
/// What one investment or bond contributed to the portfolio value change. Several listings of the same asset share a row.
/// </summary>
/// <param name="Id">The asset id, or the bond id when <paramref name="IsBond"/> is set. The two ranges overlap.</param>
/// <param name="IsBond">True for a bond of the owner's bond ledger.</param>
public sealed record PortfolioReturnAttributionRow(
    long Id,
    bool IsBond,
    string Name,
    decimal ExternalCashMovement,
    decimal MarketEffect,
    decimal FeeEffect,
    decimal FxEffect);