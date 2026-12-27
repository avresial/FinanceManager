using FinanceManager.Domain.Administration.Monitoring;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.ValueObjects;
using FinanceManager.Infrastructure.Features.Administration.Repositories;
using FinanceManager.Infrastructure.Features.Identity.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class AdministrationDashboardQueriesTests
{
    private static readonly DateTime _midnight = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DailyCounts_CountEachLoginAndIncludeEmptyUtcDays(bool relational)
    {
        var ct = TestContext.Current.CancellationToken;
        var counter = new ReadCounter();
        await using var context = await CreateDatabase(relational, counter, ct);
        DateTime[] loginTimes = [_midnight.AddTicks(-10), _midnight, _midnight.AddTicks(10), _midnight.AddDays(2)];
        context.ActiveUsers.AddRange(loginTimes.Select(time => new ActiveUser { UserId = 1, LoginTime = time }));
        await context.SaveChangesAsync(ct);
        var repository = new ActiveUsersRepository(context);
        var day = DateOnly.FromDateTime(_midnight);

        var counts = await repository.GetActiveUsersCount(day.AddDays(-1), day.AddDays(1));

        Assert.Equal([(day.AddDays(-1), 1), (day, 2), (day.AddDays(1), 0)], counts);
        if (relational) Assert.Equal(1, counter.Reads);
        Assert.Empty(await repository.GetActiveUsersCount(day, day.AddDays(-1)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Owners_IncludeEveryLedgerAndZeroPositions_ButExcludeEmptyAndDeletedOwners(bool relational)
    {
        var ct = TestContext.Current.CancellationToken;
        var counter = new ReadCounter();
        await using var context = await CreateDatabase(relational, counter, ct);
        context.Users.AddRange(Enumerable.Range(1, 6).Reverse().Select(id => new UserDto { Id = id, Login = $"user{id}", Password = "hash", CreationDate = _midnight }));
        context.CurrencyEntries.AddRange(
            new CashEntry(1, _midnight, 0) { UserId = 4, CurrencyId = 0 },
            new CashEntry(2, _midnight, 20) { UserId = 5, CurrencyId = 0 },
            new CashEntry(3, _midnight, 30) { UserId = 7, CurrencyId = 0 });
        context.BondEntries.Add(new BondEntry(1, _midnight, 3, 10) { UserId = 2 });
        context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = 3,
            AssetListingId = 10,
            TradeDate = DateOnly.FromDateTime(_midnight),
            Type = InvestmentTransactionType.Buy,
            Quantity = 1,
            UnitPrice = 2,
            Currency = "PLN"
        });
        await context.SaveChangesAsync(ct);
        context.CurrencyEntries.Remove(context.CurrencyEntries.Local.Single(entry => entry.UserId == 5));
        await context.SaveChangesAsync(ct);
        var before = counter.Reads;

        var owners = await new UserRepository(context).GetUserIdsWithFinancialEntries(ct);

        Assert.Equal([2, 3, 4], owners);
        if (relational) Assert.Equal(1, counter.Reads - before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DashboardQueries_TranslateToSetBasedSql(bool postgres)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (postgres) options.UseNpgsql("Host=localhost;Database=translation");
        else options.UseSqlServer("Server=localhost;Database=translation");
        using var context = new AppDbContext(options.Options);
        var day = DateOnly.FromDateTime(_midnight);
        var counts = new ActiveUsersRepository(context).QueryDailyCounts(day, day.AddDays(31)).ToQueryString();
        var owners = new UserRepository(context).QueryUserIdsWithFinancialEntries().ToQueryString();

        Assert.Contains(postgres ? "date_trunc('day'" : "CONVERT(date,", counts, StringComparison.OrdinalIgnoreCase);
        if (postgres) Assert.Contains("'UTC'", counts, StringComparison.Ordinal);
        Assert.Contains("GROUP BY", counts, StringComparison.Ordinal);
        Assert.Contains(postgres ? "\"LoginTime\" >= @" : "[LoginTime] >= @", counts, StringComparison.Ordinal);
        Assert.Contains(postgres ? "\"LoginTime\" < @" : "[LoginTime] < @", counts, StringComparison.Ordinal);
        Assert.Contains("CurrencyEntries", owners, StringComparison.Ordinal);
        Assert.Contains("BondEntries", owners, StringComparison.Ordinal);
        Assert.Contains("InvestmentTransactions", owners, StringComparison.Ordinal);
        Assert.Contains("EXISTS", owners, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DashboardQueries_ExecuteOnRelationalDatabase_AndRefreshAfterFirstEntry(bool postgres)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), "Docker is required to exercise the relational queries.");
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (postgres) options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
        else options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));

        await using var reader = new AppDbContext(options.Options);
        await reader.Database.EnsureCreatedAsync(ct);
        var user = new UserDto { Login = "first-entry", Password = "hash", CreationDate = _midnight };
        reader.Users.Add(user);
        reader.ActiveUsers.AddRange(
            new ActiveUser { UserId = 1, LoginTime = _midnight.AddTicks(-10) },
            new ActiveUser { UserId = 1, LoginTime = _midnight },
            new ActiveUser { UserId = 1, LoginTime = _midnight.AddTicks(10) });
        await reader.SaveChangesAsync(ct);

        var day = DateOnly.FromDateTime(_midnight);
        Assert.Equal([(day.AddDays(-1), 1), (day, 2), (day.AddDays(1), 0)],
            await new ActiveUsersRepository(reader).GetActiveUsersCount(day.AddDays(-1), day.AddDays(1)));

        var users = new UserRepository(reader);
        var previousOwnerList = await users.GetUsersIds(0, int.MaxValue).ToListAsync(ct);
        var selectedOwners = await users.GetUserIdsWithFinancialEntries(ct);

        // A separate writer commits between owner selection and the valuation reads.
        await using var writer = new AppDbContext(options.Options);
        writer.CurrencyEntries.Add(new CashEntry(0, _midnight.AddDays(-1), 25m) { UserId = user.Id, CurrencyId = 0 });
        await writer.SaveChangesAsync(ct);

        // The previous loop would visit this owner and see the newly committed, backdated position.
        Assert.Equal([user.Id], previousOwnerList);
        var positions = await new CashTransactionRepository(reader).GetPositions(user.Id, _midnight, ct);
        Assert.Equal(25m, Assert.Single(positions).Value);
        Assert.Empty(selectedOwners);
        Assert.Equal([user.Id], await users.GetUserIdsWithFinancialEntries(ct));
    }

    private static async Task<AppDbContext> CreateDatabase(bool relational, ReadCounter counter, CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().AddInterceptors(counter);
        if (relational) options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
        else options.UseInMemoryDatabase(Guid.NewGuid().ToString());
        var context = new AppDbContext(options.Options);
        if (relational) await context.Database.OpenConnectionAsync(ct);
        await context.Database.EnsureCreatedAsync(ct);
        return context;
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Reads { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)) Reads++;
            return ValueTask.FromResult(result);
        }
    }
}