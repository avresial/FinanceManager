using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Cash.Imports;

namespace FinanceManager.Domain.Transactions.Import;

public record ImportConflict(
    CurrencyEntryImport? ImportEntry,
    CashEntry? ExistingEntry,
    string Reason,
    string? ConflictId = null,
    int ExistingMatchCount = 0,
    CashEntry? MatchedExistingEntry = null)
{
    // Posting dates are stored/compared at second precision across the app. Truncating
    // both sides keeps legacy fractional-second DB entries comparable with second-precision
    // CSV imports.
    public bool IsExactMatch =>
        ImportEntry is not null && ExistingEntry is not null &&
        TruncateToSecond(ImportEntry.PostingDate) == TruncateToSecond(ExistingEntry.PostingDate) &&
        ImportEntry.ValueChange == ExistingEntry.ValueChange;

    public DateTime DateTime => ImportEntry?.PostingDate ?? ExistingEntry!.PostingDate;

    private static DateTime TruncateToSecond(DateTime d) =>
        new(d.Year, d.Month, d.Day, d.Hour, d.Minute, d.Second, d.Kind);
};