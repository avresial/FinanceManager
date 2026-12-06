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
    /// Replaces each (UTC day, bond definition) the file rows fall on with exactly those rows: the owner's entries of that
    /// definition on that day are deleted and the rows inserted, all in one atomic operation, so a retry gives the same
    /// result. Throws <see cref="InvalidOperationException"/> when the net increase exceeds the plan limit.
    /// </summary>
    Task<BondImportResult> ReplaceOwnerDays(int userId, IEnumerable<BondEntryImport> fileRows, CancellationToken cancellationToken);
}