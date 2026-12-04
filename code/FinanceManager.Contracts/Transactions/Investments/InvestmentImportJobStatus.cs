namespace FinanceManager.Contracts.Transactions.Investments;

public sealed record InvestmentImportJobStatus(
    Guid JobId,
    bool IsComplete,
    int Imported,
    int Failed,
    int ExactMatches,
    int SkippedConflicts,
    IReadOnlyList<string> Errors,
    IReadOnlyList<InvestmentImportConflict> Conflicts);