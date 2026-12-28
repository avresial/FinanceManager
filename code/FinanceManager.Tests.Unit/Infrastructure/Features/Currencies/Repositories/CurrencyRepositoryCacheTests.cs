using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Currencies.Repositories;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public sealed class CurrencyRepositoryCacheTests
{
    // The rate-card pattern: one request resolves the display currency through GetCurrencies and
    // then calls GetOrAdd once per foreign-currency transaction. The cache must bring the whole
    // request down to the two reads its first access pays for, however many lookups follow.
    [Fact]
    public async Task RateCardPattern_ReadsTheCurrencyTableTwicePerScope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        var counter = new ReadCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(counter)
            .Options;

        await using (var warmUp = new AppDbContext(options))
            await new CurrencyRepository(warmUp).GetCurrencies(ct).ToListAsync(ct);

        for (var request = 0; request < 3; request++)
        {
            counter.Reset();
            await using var scopeContext = new AppDbContext(options);
            var repository = new CurrencyRepository(scopeContext);
            var currency = await repository.GetCurrencies(ct).SingleAsync(x => x.Id == DefaultCurrency.USD.Id, ct);
            Assert.Equal("USD", currency.ShortName);
            foreach (var code in new[] { "EUR", "EUR", "GBP", "GBP", "CHF", "CHF" })
                Assert.Equal(code, (await repository.GetOrAdd(code, code, ct)).ShortName);

            // Once for the default check, once for the list the request then serves from cache.
            Assert.Equal(2, counter.Reads);
        }
    }

    [Fact]
    public async Task RepeatedLookupsInOneScope_QueryTheDatabaseOnlyForTheFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        var counter = new ReadCounter();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(counter)
            .Options;

        // Seed the defaults in a separate scope, so the lookups below start from a stored row.
        await using (var warmUp = new AppDbContext(options))
            await new CurrencyRepository(warmUp).GetCurrencies(ct).ToListAsync(ct);

        await using var context = new AppDbContext(options);
        var repository = new CurrencyRepository(context);

        counter.Reset();
        Assert.Equal("EUR", (await repository.GetByCode(" eur ", ct))!.ShortName);
        Assert.Equal(1, counter.Reads);
        counter.Reset();
        Assert.Equal("EUR", (await repository.GetByCode("EUR", ct))!.ShortName);
        Assert.Equal(0, counter.Reads);

        counter.Reset();
        Assert.Equal("PLN", (await repository.GetCurrency(DefaultCurrency.PLN.Id, ct))!.ShortName);
        Assert.Equal(1, counter.Reads);
        counter.Reset();
        Assert.Equal("PLN", (await repository.GetCurrency(DefaultCurrency.PLN.Id, ct))!.ShortName);
        Assert.Equal(0, counter.Reads);

        counter.Reset();
        Assert.Equal("CHF", (await repository.GetOrAdd("CHF", "CHF", ct)).ShortName);
        Assert.Equal(1, counter.Reads);
        counter.Reset();
        Assert.Equal("CHF", (await repository.GetOrAdd("CHF", "CHF", ct)).ShortName);
        Assert.Equal(0, counter.Reads);
    }

    // A currency committed by another scope after this one loaded its list is still reachable:
    // every cache miss falls through to the database, and the next scope reads again.
    [Fact]
    public async Task CurrenciesAddedByAnotherScopeStayReachable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;

        await using var firstScope = new AppDbContext(options);
        var firstRepository = new CurrencyRepository(firstScope);
        await firstRepository.GetCurrencies(ct).ToListAsync(ct);

        await using var writerScope = new AppDbContext(options);
        var added = await new CurrencyRepository(writerScope).GetOrAdd("NEW", "NEW", ct);

        Assert.Equal("NEW", (await firstRepository.GetByCode("NEW", ct))!.ShortName);
        await using var nextScope = new AppDbContext(options);
        var all = await new CurrencyRepository(nextScope).GetCurrencies(ct).ToListAsync(ct);
        Assert.Contains(all, x => x.Id == added.Id && x.ShortName == "NEW");
    }

    // Within one scope the cached list grows with what GetOrAdd inserts, matching the tracked
    // entities a fresh query would have returned.
    [Fact]
    public async Task GetOrAddInsertIsVisibleToLaterReadsOfTheSameScope()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);

        Assert.Equal(13, (await repository.GetCurrencies(ct).ToListAsync(ct)).Count);
        var added = await repository.GetOrAdd("NEW", "NEW", ct);

        var all = await repository.GetCurrencies(ct).ToListAsync(ct);
        Assert.Equal(14, all.Count);
        Assert.Contains(all, x => x.Id == added.Id && x.ShortName == "NEW");
        Assert.Equal("NEW", (await repository.GetByCode("NEW", ct))!.ShortName);
    }

    // The cache serves the context's tracked entities, so repeated reads hand out the same
    // instances and the same data the queries returned without the cache.
    [Fact]
    public async Task CachedLookupsReturnTheSameDataAndInstancesAsTheDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);

        var first = await repository.GetCurrencies(ct).ToListAsync(ct);
        var second = await repository.GetCurrencies(ct).ToListAsync(ct);
        Assert.All(first.Zip(second), pair => Assert.Same(pair.First, pair.Second));
        Assert.All(first, currency =>
        {
            var stored = context.Currencies.Local.Single(x => x.Id == currency.Id);
            Assert.Same(stored, currency);
            Assert.Equal(stored.ShortName, currency.ShortName);
            Assert.Equal(stored.Symbol, currency.Symbol);
        });

        Assert.Equal("CHF", (await repository.GetByCode("CHF", ct))!.ShortName);
        Assert.Equal(0, (await repository.GetCurrency(DefaultCurrency.PLN.Id, ct))!.Id);
        Assert.Equal("PLN", (await repository.GetCurrency(DefaultCurrency.PLN.Id, ct))!.ShortName);
    }

    // A missing currency still seeds the defaults and takes the next free id, as before the cache.
    [Fact]
    public async Task GetOrAdd_WhenMissing_StillSeedsDefaultsAndAssignsNextId()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await OpenDatabase(ct);
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync(ct);

        var added = await new CurrencyRepository(context).GetOrAdd("NEW", "NEW", ct);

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
        await repository.GetOrAdd("NEW", "NEW", ct); // inserts into the list being walked

        var seen = new List<Currency> { enumerator.Current };
        while (await enumerator.MoveNextAsync())
            seen.Add(enumerator.Current);

        Assert.Equal(13, seen.Count); // the walk finished on a stable snapshot
        Assert.Equal(14, (await repository.GetCurrencies(ct).ToListAsync(ct)).Count); // a fresh read sees NEW
    }

    // SQL Server resolves == case-insensitively by default, so the database can hand back a row
    // whose stored code differs from the lookup key. The cache must keep one copy of that row,
    // not append it a second time to the list GetCurrencies serves.
    [Fact]
    public async Task GetByCode_UnderCaseInsensitiveCollation_ServesOneRowNotADuplicate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using (var create = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options))
            await create.Database.EnsureCreatedAsync(ct);

        // Recreate the table with NOCASE collation, matching the production database's behaviour.
        await using var readDdl = connection.CreateCommand();
        readDdl.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'Currencies'";
        var ddl = (string?)await readDdl.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("No Currencies table.");
        var collated = Regex.Replace(ddl, """("ShortName"\s+\S+)""", "$1 COLLATE NOCASE");
        Assert.NotEqual(ddl, collated);
        await using var drop = connection.CreateCommand();
        drop.CommandText = "DROP TABLE \"Currencies\"";
        await drop.ExecuteNonQueryAsync(ct);
        await using var recreate = connection.CreateCommand();
        recreate.CommandText = collated;
        await recreate.ExecuteNonQueryAsync(ct);

        // A legacy row stored in lower case, as a case-insensitive database could hold. Id 100 is
        // clear of the fixed default ids (PLN 0, USD 1) and of the ids seeded around it.
        await using (var seed = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options))
        {
            seed.Currencies.Add(new Currency(100, "eur", "EUR"));
            await seed.SaveChangesAsync(ct);
        }

        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        var repository = new CurrencyRepository(context);

        // The lookup matches the stored row through the collation and caches it.
        Assert.Equal("eur", (await repository.GetByCode("EUR", ct))!.ShortName);
        var all = await repository.GetCurrencies(ct).ToListAsync(ct);
        var count = all.Count;

        // Asking again hits the same row through the collation; it must not be appended twice.
        Assert.Equal("eur", (await repository.GetByCode("EUR", ct))!.ShortName);
        all = await repository.GetCurrencies(ct).ToListAsync(ct);
        Assert.Equal(count, all.Count);
        Assert.Single(all, x => x.Id == 100);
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
        Assert.Equal(14, await context.Currencies.CountAsync(ct)); // visible inside the transaction
        await transaction.RollbackAsync(ct);
        await transaction.DisposeAsync();

        var all = await repository.GetCurrencies(ct).ToListAsync(ct);
        Assert.Equal(13, all.Count); // no phantom NEW in the cached list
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