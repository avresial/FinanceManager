using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;

internal class BondDetailsRepository(AppDbContext context) : IBondDetailsRepository
{
    public async Task<T> InOneStepAsync<T>(Func<Task<T>> change, CancellationToken cancellationToken = default)
    {
        if (!context.Database.IsRelational()) return await change();

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var result = await change();
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        // Outside the transaction, so it is rolled back by now.
        // PostgreSQL can also refuse one of two changes to different bonds, so this does not claim that this one has changed.
        catch (Exception exception) when (exception.IsWriteConflict())
        {
            context.ChangeTracker.Clear();
            throw new BondChangeRefusedException("Another change was made at the same moment. Check the bond and try again.", exception);
        }
    }

    public async Task<int> AddAsync(BondDetails bond, CancellationToken cancellationToken = default)
    {
        NormalizeCurrencyTracking(bond);
        bond.Revision = 0;
        context.Bonds.Add(bond);
        await context.SaveChangesAsync(cancellationToken);
        return bond.Id;
    }

    public Task<bool> HasTransactionsAsync(int id, CancellationToken cancellationToken = default)
        => context.BondEntries.AnyAsync(entry => entry.BondDetailsId == id, cancellationToken);

    public async Task<bool> DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var existing = await context.Bonds.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (existing is null) return false;
        context.Bonds.Remove(existing);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        // A first transaction was saved after the caller checked for them.
        catch (DbUpdateException exception) when (exception.Violates(BondEntryConfiguration.BondForeignKey))
        {
            context.ChangeTracker.Clear();
            throw new BondChangeRefusedException(BondChangeRefusedException.HasTransactions, exception);
        }
        return true;
    }

    public IAsyncEnumerable<BondDetails> GetAllAsync(CancellationToken cancellationToken = default)
        => context.Bonds.Include(b => b.CalculationMethods).Include(b => b.Currency).AsAsyncEnumerable();

    public async Task<BondDetails?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        => await context.Bonds.Include(b => b.CalculationMethods).Include(b => b.Currency).FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<BondDetails>> GetByIdsAsync(
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
            return [];

        return await context.Bonds
            .AsNoTracking()
            .Include(b => b.CalculationMethods)
            .Include(b => b.Currency)
            .Where(b => ids.Contains(b.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<int, string>> GetNamesByIdsAsync(
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
            return new Dictionary<int, string>();

        return await context.Bonds
            .AsNoTracking()
            .Where(b => ids.Contains(b.Id))
            .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
    }

    public async Task<IReadOnlyList<BondDetails>> GetByIssuerAsync(string issuer, CancellationToken cancellationToken = default)
        => await context.Bonds.Include(b => b.CalculationMethods).Include(b => b.Currency).Where(x => x.Issuer == issuer).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetIssuersAsync(CancellationToken cancellationToken = default)
        => await context.Bonds.AsNoTracking()
            .Select(b => b.Issuer)
            .Where(issuer => issuer != null && issuer != string.Empty)
            .Distinct()
            .OrderBy(issuer => issuer)
            .ToListAsync(cancellationToken);

    public async Task<bool> UpdateAsync(BondDetails bond, CancellationToken cancellationToken = default)
    {
        NormalizeCurrencyTracking(bond);
        bond.Revision++;
        context.Update(bond);

        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private void NormalizeCurrencyTracking(BondDetails bond)
    {
        if (bond.Currency is null) return;

        var tracked = context.ChangeTracker
            .Entries<Currency>()
            .FirstOrDefault(x => x.Entity.Id == bond.Currency.Id)
            ?.Entity;

        if (tracked is not null)
        {
            bond.Currency = tracked;
            return;
        }

        if (context.Entry(bond.Currency).State == EntityState.Detached)
        {
            context.Attach(bond.Currency);
        }
    }
}