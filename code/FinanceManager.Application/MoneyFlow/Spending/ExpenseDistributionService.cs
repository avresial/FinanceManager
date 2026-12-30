using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;

namespace FinanceManager.Application.MoneyFlow.Spending;

public class ExpenseDistributionService(IEnumerable<IExpenseDistributionServiceTyped> typedServices) : IExpenseDistributionService
{
    public async Task<List<NameValueResult>> GetExpenseDistribution(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        Dictionary<string, decimal> aggregated = [];

        cancellationToken.ThrowIfCancellationRequested();
        foreach (var service in typedServices)
        {
            var results = await service.GetExpenseDistribution(userId, currency, start, end, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var result in results)
            {
                aggregated[result.Name] = aggregated.GetValueOrDefault(result.Name) + result.Value;
            }
        }

        return aggregated
            .Select(kv => new NameValueResult(kv.Key, Math.Round(kv.Value, 2)))
            .OrderBy(r => r.Name)
            .ToList();
    }
}