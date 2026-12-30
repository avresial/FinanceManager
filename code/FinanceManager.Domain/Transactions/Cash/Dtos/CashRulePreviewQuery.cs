using FinanceManager.Domain.TransactionRules.Conditions;
using FinanceManager.Domain.Transactions.Shared.Dtos;

namespace FinanceManager.Domain.Transactions.Cash.Dtos;

/// <summary>
/// Reads one page of cash entries after applying supported direction and amount conditions from a draft rule.
/// The caller still evaluates the full rule against each candidate.
/// </summary>
public sealed record CashRulePreviewQuery(int Take, OwnerHistoryBoundary? Boundary, IReadOnlyCollection<ITransactionRuleCondition> Conditions)
    : OwnerHistoryQuery(null, null, Take, Boundary);