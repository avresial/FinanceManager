using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Labels.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceManager.Infrastructure.Features.Labels.Repositories;

internal class FinancialLabelsRepository(AppDbContext context) : IFinancialLabelsRepository
{
    // Reading labels goes on, and so does putting them on cash and investment transactions. The in-memory database has no transactions.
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

    // One array parameter keeps a request of any size within the provider's SQL parameter limit.
    public Task<List<FinancialLabel>> GetLabelsByIds(int[] ids, CancellationToken cancellationToken = default) =>
        context.FinancialLabels.AsNoTracking()
            .Where(label => EF.Parameter(ids).Contains(label.Id))
            .Include(x => x.Classifications)
            .OrderBy(label => label.Id)
            .ToListAsync(cancellationToken);

    public async Task<List<FinancialLabel>> GetPage(int index, int count, CancellationToken cancellationToken = default)
    {
        if (count <= 0)
            return [];

        return await context.FinancialLabels.AsNoTracking()
            .OrderBy(x => x.Id)
            .Skip(Math.Max(index, 0))
            .Take(count)
            .Include(x => x.Classifications)
            .ToListAsync(cancellationToken);
    }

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