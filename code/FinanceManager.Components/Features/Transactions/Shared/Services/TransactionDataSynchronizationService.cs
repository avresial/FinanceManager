namespace FinanceManager.Components.Features.Transactions.Shared.Services;

/// <summary>
/// Announces that this session saved, deleted or imported transactions. Registered <see cref="ITransactionsChangedHandler"/>s
/// always run; pages that are open subscribe to <see cref="TransactionsChanged"/> to reload.
/// </summary>
public class TransactionDataSynchronizationService(IEnumerable<ITransactionsChangedHandler>? handlers = null)
{
    private readonly ITransactionsChangedHandler[] _handlers = [.. handlers ?? []];

    public event Action? TransactionsChanged;

    public async Task NotifyTransactionsChangedAsync()
    {
        // Each handler marks its state stale before its first await, so a page reloading from the event below already
        // sees that; the slower part (clearing browser storage) finishes alongside the reload.
        var handled = Task.WhenAll(_handlers.Select(handler => handler.OnTransactionsChangedAsync()));
        TransactionsChanged?.Invoke();
        await handled;
    }
}