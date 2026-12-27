using FinanceManager.Domain.Transactions.Bonds.Imports;

namespace FinanceManager.Application.Transactions.Import;

public interface IBondImportService
{
    /// <summary>
    /// Imports into the owner's pool; each row names its bond definition. Every row the owner has for a row's
    /// definition is compared. Exact matches are treated as already present; on a day with one, the incoming surplus and the owner's rows missing
    /// from the file are reported as conflicts.
    /// </summary>
    Task<BondImportResult> ImportOwnerEntries(int userId, IEnumerable<BondEntryImport> entries, CancellationToken cancellationToken);

    /// <summary>
    /// Makes each (UTC day, bond definition) the file rows fall on match those rows: saved rows that pair with a file
    /// row stay untouched, saved rows missing from the file are deleted and the file's surplus rows are inserted, all in
    /// one atomic operation, so a retry changes nothing more. When a day that would change has other saved entries than
    /// <paramref name="reviewedDays"/> says, or is not in it, nothing is saved and <see cref="BondImportResult.Conflicts"/> and
    /// <see cref="BondImportResult.ReviewedDays"/> hold the fresh comparison; otherwise both are empty. <see cref="BondImportResult.Imported"/> counts the inserted
    /// rows. Throws <see cref="InvalidOperationException"/> when the net increase exceeds the plan limit.
    /// </summary>
    Task<BondImportResult> ReplaceOwnerDays(int userId, IEnumerable<BondEntryImport> fileRows,
        IReadOnlyCollection<BondImportReviewedDay> reviewedDays, CancellationToken cancellationToken);
}