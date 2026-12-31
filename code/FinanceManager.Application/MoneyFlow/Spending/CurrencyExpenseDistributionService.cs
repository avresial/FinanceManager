using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;

namespace FinanceManager.Application.MoneyFlow.Spending;

public class CurrencyExpenseDistributionService(ICashTransactionReader cashTransactionReader, IFinancialLabelsRepository financialLabelsRepository) : IExpenseDistributionServiceTyped
{
    public Task<List<NameValueResult>> GetExpenseDistribution(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken = default) =>
        GetExpenseDistribution(userId, currency, start, end, cancellationToken, new DashboardCashReads());

    internal async Task<List<NameValueResult>> GetExpenseDistribution(int userId, Currency currency, DateTime start, DateTime end, CancellationToken cancellationToken, DashboardCashReads cashReads)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);

        var labelsById = (await financialLabelsRepository.GetLabels(cancellationToken).ToListAsync(cancellationToken)).ToDictionary(label => label.Id);
        Dictionary<string, decimal> totals = [];
        Dictionary<int, string?> singleLabelCategories = [];

        foreach (var entry in await cashReads.GetOutflows(cashTransactionReader, userId, start, end, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var labelIds = entry.LabelIds;
            if (labelIds.Count == 0) continue;

            string? category;
            if (labelIds.Count == 1)
            {
                var labelId = labelIds[0];
                if (!singleLabelCategories.TryGetValue(labelId, out category))
                {
                    category = labelsById.TryGetValue(labelId, out var label)
                        ? FinancialLabelClassificationCatalog.ResolveClassification([label])
                        : null;
                    singleLabelCategories.Add(labelId, category);
                }
            }
            else
            {
                category = FinancialLabelClassificationCatalog.ResolveClassification(labelIds.Select(id => labelsById.GetValueOrDefault(id)).OfType<FinancialLabel>());
            }

            if (category is null) continue;

            totals[category] = totals.GetValueOrDefault(category) + Math.Abs(entry.ValueChange);
        }

        return totals
            .Select(kv => new NameValueResult(kv.Key, Math.Round(kv.Value, 2)))
            .OrderBy(r => r.Name)
            .ToList();
    }
}