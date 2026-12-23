using FinanceManager.Domain.Alerts.Entities;
using FinanceManager.Domain.Alerts.Models;

namespace FinanceManager.Domain.Alerts.Repositories;

public interface IFinancialAlertRepository
{
    Task<IReadOnlyList<FinancialAlert>> GetAlertsByUserId(int userId, CancellationToken cancellationToken = default);
    Task<FinancialAlert?> GetById(int userId, Guid alertId, CancellationToken cancellationToken = default);
    Task<FinancialAlert> Add(FinancialAlert alert, CancellationToken cancellationToken = default);
    Task Update(FinancialAlert alert, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves only what an evaluation changes: status, last trigger and fingerprint, never the settings. Saves nothing and returns
    /// false when the stored alert is no longer in the <paramref name="evaluated"/> state.
    /// </summary>
    Task<bool> TrySaveTriggerState(FinancialAlert alert, AlertTriggerState evaluated, CancellationToken cancellationToken = default);
    Task<bool> Delete(int userId, Guid alertId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, FinancialAlertEvaluationData>> GetAllTimeEvaluationData(
        int userId,
        IReadOnlyCollection<FinancialAlert> alerts,
        DateTime endDate,
        CancellationToken cancellationToken = default,
        bool includeAllMatchingTransactions = false);
}