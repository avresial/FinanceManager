namespace FinanceManager.Components.Features.Transactions.Shared.Services;

public class TransactionDataSynchronizationService
{
    public event Action? TransactionsChanged;

    /// <summary>
    /// When this session last published a change (add, edit, delete, import). A UI snapshot saved before it shows the
    /// data as it was before the user's own change, so it must not be painted.
    /// </summary>
    public DateTime? LastChangedAtUtc { get; private set; }

    public async Task NotifyTransactionsChangedAsync()
    {
        LastChangedAtUtc = DateTime.UtcNow;
        TransactionsChanged?.Invoke();
        await Task.CompletedTask;
    }
}