using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;

namespace FinanceManager.Domain.MoneyFlow.Services;

public interface ILabelsValueService
{
    Task<List<LabelSpending>> GetLabelsValue(int userId, Currency currency, DateTime end,
        ISet<string> skippedCurrencies, CancellationToken cancellationToken = default);

    Task<List<LabelPayment>> GetLabelPayments(int userId, Currency currency, DateTime end,
        int? labelId, CancellationToken cancellationToken = default);
}