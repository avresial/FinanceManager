namespace FinanceManager.Domain.Portfolio.Valuation.Dtos;

/// <summary>
/// An open holding at the end of a day, valued at its market price or, when <paramref name="IsCost"/>, at its remaining purchase cost.
/// Value is null when neither is known.
/// </summary>
public sealed record InvestmentDayValue(DateTime Date, long AssetListingId, decimal? Value, string Currency, bool IsCost);
