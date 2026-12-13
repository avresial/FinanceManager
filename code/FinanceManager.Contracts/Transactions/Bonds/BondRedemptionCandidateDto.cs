namespace FinanceManager.Contracts.Transactions.Bonds;

public sealed record BondRedemptionCandidateDto(
    int BondDetailsId,
    string Name,
    long SaleEntryId,
    DateTime PostingDate,
    decimal SaleUnits,
    decimal ResidualUnits,
    decimal CorrectedSaleUnits);