namespace FinanceManager.Contracts.Transactions.Bonds;

/// <summary>The sale and balance the owner reviewed. Only the server computes the replacement quantity.</summary>
public sealed record ConfirmBondRedemptionRequest(
    int BondDetailsId,
    DateTime PostingDate,
    decimal SaleUnits,
    decimal ResidualUnits,
    bool ConfirmFullRedemption);