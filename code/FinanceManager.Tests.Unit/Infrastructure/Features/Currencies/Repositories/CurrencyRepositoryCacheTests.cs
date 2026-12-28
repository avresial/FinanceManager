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