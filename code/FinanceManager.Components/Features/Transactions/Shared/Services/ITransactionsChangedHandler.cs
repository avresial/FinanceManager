namespace FinanceManager.Components.Features.Transactions.Shared.Services;

/// <summary>
/// Runs whenever this session publishes a transaction change through <see cref="TransactionDataSynchronizationService"/>,
/// whether or not any page is listening. Registered in DI, so state that outlives a page, such as a stored UI
/// snapshot, is invalidated even when the change is made somewhere else (an import, a dividend on Portfolio).
/// </summary>
public interface ITransactionsChangedHandler
{
    /// <summary>Must not throw: the change has already been saved, and the publisher's own flow continues either way.</summary>
    Task OnTransactionsChangedAsync();
}