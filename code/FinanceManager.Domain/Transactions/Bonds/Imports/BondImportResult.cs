namespace FinanceManager.Domain.Transactions.Bonds.Imports;

public record BondImportResult(int Imported, int Failed, IReadOnlyList<string> Errors, IReadOnlyList<BondImportConflict> Conflicts)
{
    /// <summary>Every bond and day of <see cref="Conflicts"/>, with what identifies its saved entries.</summary>
    public IReadOnlyList<BondImportReviewedDay> ReviewedDays { get; init; } = [];
}