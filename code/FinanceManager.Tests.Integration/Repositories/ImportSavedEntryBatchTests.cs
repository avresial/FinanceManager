using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;
using Database = FinanceManager.Tests.Integration.Features.Labels.Changes.LabelRenameTests.Database;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class ImportSavedEntryBatchTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ReadsOnlySelectedOwnerPartitionDaysInBoundedBatches(string provider)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await Database.Create(provider, token);
        await using var seed = database.NewContext();
        var owner = database.UserIds[0];
        var otherOwner = database.UserIds[1];
        var start = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var dates = Enumerable.Range(0, 200).Select(index => start.AddDays(index * 2)).ToArray();
        const int currency = 1;
        const int otherCurrency = 2;
        var bondCurrency = new Currency(9000, "TST", "T");
        var firstBond = new BondDetails("First bond", "Issuer", new(2020, 1, 1), new(2020, 1, 31), [], bondCurrency);
        var secondBond = new BondDetails("Second bond", "Issuer", new(2020, 1, 1), new(2020, 1, 31), [], bondCurrency);
        seed.AddRange(firstBond, secondBond);
        await seed.SaveChangesAsync(token);

        var cashKeys = dates.Select(day => (currency, day)).ToArray();
        var bondKeys = dates.Select((day, index) => (index % 2 == 0 ? firstBond.Id : secondBond.Id, day)).ToArray();
        var cash = cashKeys.Select(key => new CashEntry(0, key.day.AddHours(23), 1m) { UserId = owner, CurrencyId = key.currency }).ToArray();
        var bonds = bondKeys.Select(key => new BondEntry(0, key.day, 1m, key.Item1) { UserId = owner, Description = "selected" }).ToArray();
        seed.AddRange(cash);
        seed.AddRange(bonds);
        seed.AddRange(
            new CashEntry(0, start, 1m) { UserId = otherOwner, CurrencyId = currency },
            new CashEntry(0, start, 1m) { UserId = owner, CurrencyId = otherCurrency },
            new CashEntry(0, start.AddDays(1), 1m) { UserId = owner, CurrencyId = currency },
            new BondEntry(0, start, 1m, firstBond.Id) { UserId = otherOwner, Description = "other owner" },
            new BondEntry(0, start, 1m, secondBond.Id) { UserId = owner, Description = "other partition" },
            new BondEntry(0, start.AddDays(1), 1m, firstBond.Id) { UserId = owner, Description = "other day" });
        await seed.SaveChangesAsync(token);

        var reads = 0;
        var options = new DbContextOptionsBuilder<AppDbContext>((DbContextOptions<AppDbContext>)seed.GetService<IDbContextOptions>())
            .LogTo(_ => reads++, [RelationalEventId.CommandExecuted]).Options;
        await using var context = new AppDbContext(options);
        foreach (var (days, expectedReads) in new[] { (20, 1), (200, 4) })
        {
            reads = 0;
            var actualCash = await new CashEntryRepository(context).GetByOwnerDays(owner, cashKeys[..days], token);
            Assert.Equal(expectedReads, reads);
            Assert.Equal(cash.Take(days).Select(row => row.EntryId).Order(), actualCash.Select(row => row.EntryId).Order());

            reads = 0;
            var actualBonds = await new BondEntryRepository(context).GetByOwnerDays(owner, bondKeys[..days], token);
            Assert.Equal(expectedReads, reads);
            Assert.Equal(bonds.Take(days).Select(row => row.EntryId).Order(), actualBonds.Select(row => row.EntryId).Order());
        }
    }
}