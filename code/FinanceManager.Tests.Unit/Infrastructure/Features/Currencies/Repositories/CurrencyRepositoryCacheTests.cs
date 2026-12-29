using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Currencies.Repositories;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public sealed class CurrencyRepositoryCacheTests
{
    [Fact]
    public async Task RepeatedPriceLookups_ReadOncePerDistinctCodePerScope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        var counter = new ReadCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).AddInterceptors(counter).Options;
        await using (var seed = new AppDbContext(options))
            await new CurrencyRepository(seed).GetCurrencies(ct).ToListAsync(ct);

        for (var scope = 0; scope < 2; scope++)
        {
            counter.Reset();
            await using var context = new AppDbContext(options);
            var repository = new CurrencyRepository(context);
            foreach (var code in new[] { "EUR", "USD", "GBP", " eur ", "USD", "GBP" })
            {
                var currency = await repository.GetOrAdd(code, code, ct);
                Assert.Equal(code.Trim().ToUpperInvariant(), currency.ShortName);
                Assert.Same(currency, await repository.GetByCode(code, ct));
            }

            Assert.Equal(3, counter.Reads);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.GetOrAdd("USD", "$", cancelled.Token));
        }
    }

    [Fact]
    public async Task GetByCode_AfterTrackerClear_ReturnsTheCurrentTrackedEntity()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);
        var original = await repository.GetOrAdd("EUR", "€", ct);
        context.ChangeTracker.Clear();

        var current = await repository.GetByCode("EUR", ct);

        Assert.NotSame(original, current);
        Assert.Same(context.Currencies.Local.Single(), current);
    }

    [Fact]
    public async Task CurrenciesAddedByAnotherScopeStayReachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var firstScope = new AppDbContext(options);
        var firstRepository = new CurrencyRepository(firstScope);
        await firstRepository.GetCurrencies(ct).ToListAsync(ct);

        Assert.Null(await firstRepository.GetByCode("NEW", ct));
        await using var writerScope = new AppDbContext(options);
        var added = await new CurrencyRepository(writerScope).GetOrAdd("NEW", "NEW", ct);

        Assert.Contains(await firstRepository.GetCurrencies(ct).ToListAsync(ct), x => x.Id == added.Id);
        Assert.Equal("NEW", (await firstRepository.GetByCode("NEW", ct))!.ShortName);
    }

    [Fact]
    public async Task GetOrAdd_WhenMissing_StillSeedsDefaultsAndAssignsNextId()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);
        var added = await repository.GetOrAdd("NEW", "NEW", ct);
        Assert.Same(added, await repository.GetOrAdd("new", null, ct));

        Assert.Equal("NEW", added.ShortName);
        Assert.Equal(13, added.Id);
        Assert.Equal(14, await context.Currencies.CountAsync(ct));
        Assert.Equal("PLN", (await new CurrencyRepository(context).GetByCode("PLN", ct))!.ShortName);
        Assert.Equal("EUR", (await new CurrencyRepository(context).GetByCode("EUR", ct))!.ShortName);
    }

    // A caller walking the list while another operation in the same scope inserts a currency must
    // not find the list mutated under it: GetCurrencies serves a snapshot.
    [Fact]
    public async Task GetCurrencies_EnumerationSurvivesAnInsertFromTheSameScope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);
        await repository.GetCurrencies(ct).ToListAsync(ct);

        await using var enumerator = repository.GetCurrencies(ct).GetAsyncEnumerator(ct);
        Assert.True(await enumerator.MoveNextAsync());
        await repository.GetOrAdd("NEW", "NEW", ct);

        var seen = new List<Currency> { enumerator.Current };
        while (await enumerator.MoveNextAsync())
            seen.Add(enumerator.Current);

        Assert.Equal(13, seen.Count); // the walk finished on a stable snapshot
        Assert.Equal(14, (await repository.GetCurrencies(ct).ToListAsync(ct)).Count); // a fresh read sees NEW
    }

    [Theory]
    [InlineData("NOCASE", true)]
    [InlineData("BINARY", false)]
    public async Task GetByCode_RespectsDatabaseCollation(string collation, bool matches)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE Currencies (Id INTEGER PRIMARY KEY, ShortName TEXT COLLATE {collation} UNIQUE, Symbol TEXT);
            INSERT INTO Currencies VALUES (100, 'eur', 'EUR');
            """;
        await command.ExecuteNonQueryAsync(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);

        var stored = await repository.GetCurrencies(ct).SingleAsync(x => x.Id == 100, ct);
        Assert.Same(matches ? stored : null, await repository.GetByCode("EUR", ct));
        Assert.Same(matches ? stored : null, await repository.GetByCode(" eur ", ct));
        Assert.Single(await repository.GetCurrencies(ct).ToListAsync(ct), x => x.Id == 100);
    }

    [Fact]
    public async Task GetCurrencies_AfterExplicitCommit_IncludesNewCurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);
        await repository.GetCurrencies(ct).ToListAsync(ct);

        await using (var transaction = await context.Database.BeginTransactionAsync(ct))
        {
            await repository.GetOrAdd("NEW", "NEW", ct);
            await transaction.CommitAsync(ct);
        }

        Assert.Single(await repository.GetCurrencies(ct).ToListAsync(ct), x => x.ShortName == "NEW");
    }

    // A caller that rolls back a transaction must not leave cached rows the database never kept:
    // reads and writes inside an explicit transaction bypass the cache.
    [Fact]
    public async Task GetOrAdd_UnderARolledBackTransaction_LeavesNoPhantomRow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);
        Assert.Equal(13, (await repository.GetCurrencies(ct).ToListAsync(ct)).Count);

        var transaction = await context.Database.BeginTransactionAsync(ct);
        var added = await repository.GetOrAdd("NEW", "NEW", ct);
        Assert.Equal("NEW", added.ShortName);
        Assert.Same(added, await repository.GetByCode("NEW", ct));
        await transaction.RollbackAsync(ct);
        await transaction.DisposeAsync();

        var all = await repository.GetCurrencies(ct).ToListAsync(ct);
        Assert.Equal(13, all.Count);
        Assert.DoesNotContain(all, x => x.ShortName == "NEW");
        Assert.Null(await repository.GetByCode("NEW", ct));
        Assert.Equal(13, await context.Currencies.CountAsync(ct));
    }

    private static async Task<SqliteConnection> OpenDatabase(CancellationToken ct)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync(ct);
        return connection;
    }

    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Reads { get; private set; }

        public void Reset() => Reads = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)) Reads++;
            return ValueTask.FromResult(result);
        }
    }
}