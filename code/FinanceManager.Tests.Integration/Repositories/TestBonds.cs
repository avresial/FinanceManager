using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Infrastructure.Persistence;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Bonds for tests that store bond transactions: the foreign key refuses a transaction without its bond.</summary>
internal static class TestBonds
{
    public static void AddBonds(this AppDbContext context, params int[] ids)
    {
        // An id of its own, so it never meets a currency that a test adds.
        var currency = new Domain.Currencies.Entities.Currency(9000, "TST", "T");
        context.Bonds.AddRange(ids.Select(id => new BondDetails($"Bond {id}", "Issuer", new(2020, 1, 1), new(2020, 1, 31), [], currency) { Id = id }));
        context.SaveChanges();
        context.ChangeTracker.Clear();
    }
}