namespace FinanceManager.Domain.MoneyFlow.Entities;

/// <summary>Whether a user has ever had an asset and ever had a liability, including ones sold or paid off since.</summary>
public sealed record WealthHistory(bool HasHadAssets, bool HasHadLiabilities);