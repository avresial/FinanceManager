using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Cash.Repositories;

namespace FinanceManager.Application.MoneyFlow.LabelsValue;

public class LabelsValueService(ICashTransactionReader cashTransactionReader, IFinancialLabelsRepository financialLabelsRepository) : ILabelsValueService
{
    public async Task<List<NameValueResult>> GetLabelsValue(int userId, DateTime start, DateTime end, CancellationToken cancellationToken = default)
    {
        end = DashboardReadCutoff.Clamp(end, DateTime.UtcNow);

        var labels = await financialLabelsRepository.GetLabels(cancellationToken).ToListAsync(cancellationToken);
        var totals = await cashTransactionReader.GetLabelTotals(userId, start, end, cancellationToken);

        // TODO: Add labels for stock accounts?
        return [.. labels.Select(label => new NameValueResult { Name = label.Name, Value = totals.GetValueOrDefault(label.Id) }).OrderByDescending(x => x.Value)];
    }
}