namespace FinanceManager.Domain.Administration.Users;

public sealed record TrackedMoneySummary(decimal Amount, IReadOnlyList<string> MissingBonds);