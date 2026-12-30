using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class InvestmentPaycheckInputsTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task SalaryCurrencyAndValuationInputsAreScopedToTheOwnerAndWindow(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "Docker is required for live database tests.");
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "PostgreSql")
            options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
        else
            options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));
        await using var db = new AppDbContext(options.Options);
        await db.Database.EnsureCreatedAsync(ct);

        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(3);
        var owner = new UserDto { Login = "owner", Password = "unused", CreationDate = start };
        var other = new UserDto { Login = "other", Password = "unused", CreationDate = start };
        var salary = new FinancialLabel { Name = "Salary" };
        db.Users.AddRange(owner, other);
        db.FinancialLabels.Add(salary);
        await db.SaveChangesAsync(ct);
        db.CurrencyEntries.AddRange(
            new CashEntry(0, start, 100m) { UserId = owner.Id, CurrencyId = DefaultCurrency.USD.Id, Labels = [salary] },
            new CashEntry(0, end, 200m) { UserId = owner.Id, Labels = [salary] },
            new CashEntry(0, start, 300m) { UserId = other.Id, Labels = [salary] });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var entries = await new CashTransactionRepository(db).GetLabeledEntries(owner.Id, start, end, labelId: salary.Id, ct: ct);
        var currencies = await new CurrencyRepository(db).GetCurrencies(ct).ToDictionaryAsync(c => c.Id, cancellationToken: ct);
        var entry = Assert.Single(entries);
        Assert.Equal("USD", currencies[entry.CurrencyId].ShortName);
        Assert.Equal(100m, entry.ValueChange);
        var day = DateOnly.FromDateTime(end);
        var inputs = await new InvestmentTransactionRepository(db).GetValuationInputsByUser(owner.Id, day, day, ct);
        Assert.Empty(inputs.OpeningPositions);
        Assert.Empty(inputs.InWindowTrades);
    }
}