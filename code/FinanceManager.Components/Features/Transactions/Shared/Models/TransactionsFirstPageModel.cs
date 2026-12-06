using FinanceManager.Contracts.Dashboard;

namespace FinanceManager.Components.Features.Transactions.Shared.Models;

/// <summary>
/// What the Transactions page renders from its first feed page: the page as served (rows and the cursor Load more
/// continues from) and whether the owner has recorded nothing at all, which picks the empty-state text.
/// </summary>
public sealed record TransactionsFirstPageModel(TransactionLogItemsPageDto Page, bool OwnerHasNoTransactions);