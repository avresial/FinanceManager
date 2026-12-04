namespace FinanceManager.Components.Features.Transactions.Components;

/// <summary>
/// Kinds offered by the Transactions page Add dialog. Kept separate from <see cref="Domain.Dashboard.Dtos.TransactionKind"/>
/// because dividends are recorded via <c>OwnerDividendsController</c> and are not part of the transaction log feed.
/// </summary>
public enum AddTransactionKind
{
    Cash,
    Bond,
    Investment,
    Dividend
}