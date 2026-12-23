using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Labels.Commands;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.Labels.Services;

public interface IRecurringTransactionDetectorService
{
    /// <summary>The recurring payments, each in the currency it is charged in.</summary>
    Task<List<RecurringTransactionResult>> GetRecurringTransactions(int userId, CancellationToken cancellationToken = default);

    /// <summary>The recurring payments converted into <paramref name="targetCurrency"/>. One without an exchange rate keeps its own currency.</summary>
    Task<List<RecurringTransactionResult>> GetRecurringTransactions(int userId, Currency targetCurrency, bool includeIncome = true, CancellationToken cancellationToken = default);

    /// <summary>The cash flows of the forecast, which reads every amount as if it were in one currency.</summary>
    Task<List<RecurringCashFlow>> GetRecurringCashFlows(
        int userId,
        DateTime asOfDate,
        CancellationToken cancellationToken = default);
    Task<bool> UpdateSubscription(
        int userId,
        Guid patternId,
        UpdateRecurringSubscription command,
        CancellationToken cancellationToken = default);
}