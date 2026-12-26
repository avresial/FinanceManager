using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Labels.Repositories;

internal class FinancialLabelsRepository(AppDbContext context) : IFinancialLabelsRepository
{
    // Only labels changes wait here: reading labels and putting them on transactions goes on. The in-memory database has no transactions.
    public Task LockForChange(CancellationToken cancellationToken = default)
    {
        if (context.Database.IsNpgsql())
            return context.Database.ExecuteSqlRawAsync("""LOCK TABLE "FinancialLabels" IN SHARE ROW EXCLUSIVE MODE""", cancellationToken);
        if (context.Database.IsSqlServer())
            return context.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = N'FinancialLabels', @LockMode = N'Exclusive', @LockOwner = N'Transaction';
                IF @result < 0 THROW 50000, 'The labels could not be locked.', 1;
                """, cancellationToken);

        return Task.CompletedTask;
    }

    public async Task<bool> Add(string name, CancellationToken cancellationToken = default)
    {
        context.FinancialLabels.Add(new FinancialLabel() { Name = name });
        return await context.SaveChangesAsync(cancellationToken) == 1;
    }

    public async Task<bool> Delete(int id, CancellationToken cancellationToken = default)
    {
        var elementToRemove = await context.FinancialLabels.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (elementToRemove is null) return false;
        context.FinancialLabels.Remove(elementToRemove);
        return await context.SaveChangesAsync(cancellationToken) == 1;
    }

    public Task<int> GetCount(CancellationToken cancellationToken = default) => context.FinancialLabels.AsNoTracking().CountAsync(cancellationToken);
    public IAsyncEnumerable<FinancialLabel> GetLabels(CancellationToken cancellationToken = default) =>
        context.FinancialLabels.AsNoTracking().Include(x => x.Classifications).AsAsyncEnumerable();

    public Task<FinancialLabel> GetLabelsById(int id, CancellationToken cancellationToken = default) =>
        context.FinancialLabels.AsNoTracking().Include(x => x.Classifications).SingleAsync(x => x.Id == id, cancellationToken);

    public async Task<bool> UpdateName(int id, string name, CancellationToken cancellationToken = default)
    {
        var element = await context.FinancialLabels.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (element is null) return false;
        element.Name = name;

        return await context.SaveChangesAsync(cancellationToken) == 1;
    }

    public async Task<bool> AddClassification(int labelId, string kind, string value, CancellationToken cancellationToken = default)
    {
        var label = await context.FinancialLabels
            .Include(x => x.Classifications)
            .SingleAsync(x => x.Id == labelId, cancellationToken);

        var existing = label.Classifications.SingleOrDefault(x => x.Kind == kind);
        if (existing is null)
        {
            label.Classifications.Add(new FinancialLabelClassification
            {
                LabelId = labelId,
                Kind = kind,
                Value = value
            });

            return await context.SaveChangesAsync(cancellationToken) > 0;
        }

        if (existing.Value == value)
            return true;

        existing.Value = value;
        return await context.SaveChangesAsync(cancellationToken) > 0;
    }
}