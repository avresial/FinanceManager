using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public class CashDailyChangesTests
{
    private static readonly DateTime _day = new(2024, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SumsPerCurrencyAndUtcDay_ForTheOwnerOnly_UpToTheGivenTime(bool postgres)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "Docker is required to exercise the relational query.");
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (postgres) options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
        else options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));
        await using var context = new AppDbContext(options.Options);
        await context.Database.EnsureCreatedAsync(ct);
        var owner = new UserDto { Login = "owner", Password = "hash", CreationDate = _day };
        var other = new UserDto { Login = "other", Password = "hash", CreationDate = _day };
        context.Users.AddRange(owner, other);
        await context.SaveChangesAsync(ct);
        CashEntry Cash(UserDto user, int currencyId, DateTime date, decimal change) => new(0, date, change) { UserId = user.Id, CurrencyId = currencyId };
        var (pln, usd) = (DefaultCurrency.PLN.Id, DefaultCurrency.USD.Id);
        context.CurrencyEntries.AddRange(
            Cash(owner, pln, _day, -50.25m),
            // The last moment of a UTC day still belongs to it, whatever the server's time zone.
            Cash(owner, pln, _day.AddDays(1).AddSeconds(-1), 200m),
            Cash(owner, pln, _day.AddDays(1), -500m),
            Cash(owner, usd, _day, 7m),
            Cash(owner, pln, _day.AddDays(3), 1m),
            Cash(other, pln, _day, -900m));
        await context.SaveChangesAsync(ct);

        var changes = await new CashTransactionRepository(context).GetDailyChanges(owner.Id, _day.AddDays(2), ct);

        Assert.Equal(
            [new OwnerDailyChange(pln, _day, 149.75m), new OwnerDailyChange(pln, _day.AddDays(1), -500m), new OwnerDailyChange(usd, _day, 7m)],
            changes.OrderBy(change => change.PartitionId).ThenBy(change => change.Day));
    }
}