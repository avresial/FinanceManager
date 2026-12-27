using FinanceManager.Domain.Transactions.Cash.Imports;

namespace FinanceManager.Api.Features.Transactions.Cash.Services;

/// <summary>One day under review: every file row of it, and the fingerprint of the saved entries its conflicts were made from.</summary>
public sealed record CashImportReviewedDay(IReadOnlyList<CurrencyEntryImport> FileRows, string SavedFingerprint);