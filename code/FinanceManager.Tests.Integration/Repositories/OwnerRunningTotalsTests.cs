using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// The running totals behind the Transactions feed's balance and position columns, on every provider: the sum over the owner's entries
/// in the same partition ordered at or before each entry (posting date, then entry id), never over other partitions or owners.
/// PostgreSQL and SQL Server run against a disposable database when <c>FM_SEARCH_{PROVIDER}_CONNECTION</c> is set.
/// </summary>
[Trait("Category", "Integration")]
public class OwnerRunningTotalsTests
{
    private const int _owner = 5;
    private const int _other = 6;
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Cash_GetBalancesAfter_SumsThePartitionUpToEachEntry_WithIdsBreakingTies(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await RunningTotalsDatabase.Create(provider);
        var context = database.Context;
        context.CurrencyEntries.AddRange(
            Cash(1, _owner, 0, _day, 100),
            Cash(2, _owner, 0, _day.AddHours(1), -30),
            Cash(3, _owner, 0, _day.AddHours(1), 5),
            Cash(4, _owner, 1, _day, 7),
            Cash(5, _owner, 0, _day.AddDays(1), -20),
            Cash(6, _other, 0, _day, 1000));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var balances = await new CashTransactionRepository(context).GetBalancesAfter(_owner, [5, 3, 2, 4, 6, 404, 3], ct);

        // Entry 6 belongs to someone else and 404 does not exist, so neither is answered; duplicates count once.
        Assert.Equal(new Dictionary<long, decimal> { [2] = 70, [3] = 75, [4] = 7, [5] = 55 }, balances.OrderBy(x => x.Key).ToDictionary());
        Assert.Empty(await new CashTransactionRepository(context).GetBalancesAfter(_owner, [], ct));
        // Entries 2 and 5 are not adjacent: entry 3 between them is walked but not answered.
        Assert.Equal(new Dictionary<long, decimal> { [2] = 70, [5] = 55 }, (await new CashTransactionRepository(context).GetBalancesAfter(_owner, [5, 2], ct)).OrderBy(x => x.Key).ToDictionary());
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Bond_GetPositionsAfter_SumsTheDefinitionUpToEachEntry_WithIdsBreakingTies(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await RunningTotalsDatabase.Create(provider);
        var context = database.Context;
        // Definitions share the default currency instance, so only one is tracked; foreign keys are off, so definition 8 needs no row.
        context.Set<BondDetails>().Add(Definition(7));
        context.BondEntries.AddRange(
            Bond(1, _owner, 7, _day, 15),
            Bond(2, _owner, 7, _day.AddHours(2), 3),
            Bond(3, _owner, 7, _day.AddHours(2), -5),
            Bond(4, _owner, 8, _day.AddHours(1), 40),
            Bond(5, _other, 7, _day, 900));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var positions = await new BondTransactionRepository(context).GetPositionsAfter(_owner, [1, 2, 3, 4, 5], ct);

        Assert.Equal(new Dictionary<long, decimal> { [1] = 15, [2] = 18, [3] = 13, [4] = 40 }, positions.OrderBy(x => x.Key).ToDictionary());
        // Alone on the page, entry 3 still counts entry 2, which shares its posting date and has the lower id.
        Assert.Equal(new Dictionary<long, decimal> { [3] = 13 }, await new BondTransactionRepository(context).GetPositionsAfter(_owner, [3], ct));
    }

    private static CashEntry Cash(long id, int owner, int currencyId, DateTime date, decimal change) =>
        new(id, date, change) { UserId = owner, CurrencyId = currencyId };

    private static BondEntry Bond(long id, int owner, int definitionId, DateTime date, decimal change) =>
        new(id, date, change, definitionId) { UserId = owner };

    private static BondDetails Definition(int id) =>
        new($"Bond {id}", "Issuer", DateOnly.FromDateTime(_day), DateOnly.FromDateTime(_day.AddYears(1)), []) { Id = id };

    // Stable explicit IDs make the same tie-break assertions usable on every provider.
    private sealed class RunningTotalsContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CashEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondDetails>().Property(e => e.Id).ValueGeneratedNever();
        }
    }

    // Relational cases own disposable databases. Foreign keys are disabled only in this fixture so the identity graph stays out of the query contract.
    private sealed class RunningTotalsDatabase(AppDbContext context, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<RunningTotalsDatabase> Create(string provider)
        {
            var ct = TestContext.Current.CancellationToken;
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable($"FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), $"Set FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION for disposable {provider} tests.");
                var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connection };
                builder["Database"] = $"fm_totals_{Guid.NewGuid():N}";
                if (provider == "PostgreSql") options.UseNpgsql(builder.ConnectionString);
                else options.UseSqlServer(builder.ConnectionString);
            }
            var context = new RunningTotalsContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(ct);
            await context.Database.EnsureCreatedAsync(ct);
            if (provider == "PostgreSql")
            {
                await context.Database.OpenConnectionAsync(ct);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", ct);
            }
            if (provider == "SqlServer")
                await context.Database.ExecuteSqlRawAsync("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'", ct);
            return new RunningTotalsDatabase(context, provider is "PostgreSql" or "SqlServer");
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }
}