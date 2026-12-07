using FinanceManager.Domain.Transactions.Cash.Imports;
using FinanceManager.Domain.Transactions.Import;

namespace FinanceManager.Application.Transactions.Import;

public interface ICashImportService
{
    /// <summary>
    /// Imports into the owner's pool of one currency. Every row of that currency the owner has is compared.
    /// Exact matches are treated as already present; on a day with one, the incoming surplus and the owner's rows missing
    /// from the file are reported as conflicts.
    /// </summary>
    Task<ImportResult> ImportOwnerEntries(
        int userId,
        int currencyId,
        IEnumerable<CurrencyEntryImport> entries,
        CancellationToken cancellationToken,
        Func<IReadOnlyList<ImportConflict>, Task>? onConflicts = null,
        Func<int, int, int, Task>? onProgress = null);

    /// <summary>
    /// Makes each UTC day the file rows fall on match those rows in the owner's currency: saved rows that pair with a
    /// file row stay untouched, saved rows missing from the file are deleted and the file's surplus rows are inserted,
    /// all in one atomic operation. Throws <see cref="InvalidOperationException"/> when the net increase exceeds the
    /// plan limit; returns false when the write failed and nothing was changed.
    /// </summary>
    Task<bool> ReplaceOwnerDays(int userId, int currencyId, IReadOnlyCollection<CurrencyEntryImport> fileRows, CancellationToken cancellationToken);
}