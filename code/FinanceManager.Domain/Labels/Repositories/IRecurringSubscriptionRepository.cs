using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;

namespace FinanceManager.Domain.Labels.Repositories;

public interface IRecurringSubscriptionRepository
{
    Task<List<RecurringSubscription>> GetAll(int userId, CancellationToken cancellationToken = default);
    Task Save(IEnumerable<RecurringSubscription> added, CancellationToken cancellationToken = default);

    /// <summary>Removes the rows; one that a parallel request already removed is not an error.</summary>
    Task Delete(IReadOnlyCollection<RecurringSubscription> removed, CancellationToken cancellationToken = default);
    Task<bool> Update(
        int userId,
        Guid id,
        UpdateRecurringSubscription command,
        CancellationToken cancellationToken = default);
}