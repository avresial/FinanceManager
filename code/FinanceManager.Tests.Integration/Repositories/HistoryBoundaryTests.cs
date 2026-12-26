using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.ValueObjects;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>
/// The page boundary of the histories: paging through entries that share a timestamp must return each one exactly once, and the
/// query must give the database the cursor date as a plain bound, so it can start there instead of reading every newer entry again.
/// PostgreSQL runs when <c>FM_SEARCH_POSTGRESQL_CONNECTION</c> is set. SQLite derives that bound by itself, PostgreSQL does not,
/// so the bound is asserted on the SQL text.
/// </summary>
[Trait("Category", "Integration")]
public sealed class HistoryBoundaryTests
{
    private const int _owner = 5;
    private const int _entries = 30;
    private const string _dateBound = "\"PostingDate\" <= ";
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    // Three entries share each timestamp, and ids do not follow the dates.
    private static DateTime DateOf(long id) => _day.AddDays(id * 7 % _entries / 3);

    private static IEnumerable<long> NewestFirst() =>
        Enumerable.Range(1, _entries).Select(i => (long)i).OrderByDescending(DateOf).ThenByDescending(id => id);

    [Theory]
    [InlineData("InMemory", "Cash")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Cash")]
    [InlineData("PostgreSql", "Cash")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Investment")]
    public async Task History_PagesThroughEqualTimestamps_ReturningEveryEntryOnce(string provider, string kind)
    {
        await using var database = await Database.Create(provider);

        foreach (var take in new[] { 1, 2, 4 })
        {
            List<long> walked = [];
            OwnerHistoryBoundary? boundary = null;
            while (true)
            {
                var page = await database.History(kind, new OwnerHistoryQuery(null, null, take, boundary));
                walked.AddRange(page.Select(row => row.Id));
                if (page.Count < take) break;
                boundary = new OwnerHistoryBoundary(page[^1].Date, page[^1].Id, IncludeEqualId: false);
            }

            Assert.Equal(NewestFirst(), walked);
        }

        var middle = NewestFirst().ElementAt(10);
        var inclusive = await database.History(kind, new OwnerHistoryQuery(null, null, _entries, new(DateOf(middle), middle, IncludeEqualId: true)));
        Assert.Equal(NewestFirst().Skip(10), inclusive.Select(row => row.Id));
    }

    [Theory]
    [InlineData("Cash")]
    [InlineData("Bond")]
    [InlineData("Investment")]
    public async Task History_AfterACursor_BoundsTheQueryByTheCursorDate(string kind)
    {
        await using var database = await Database.Create("Sqlite");

        await database.History(kind, new OwnerHistoryQuery(null, null, 5, new(_day.AddDays(2), 4, IncludeEqualId: false)));

        Assert.Contains(_dateBound, database.LastPageQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TradePage_AfterACursor_ContinuesWithinTheSameDay_AndBoundsTheQueryByTheCursorDate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await Database.Create("Sqlite");
        var repository = new InvestmentTransactionRepository(database.Context);

        List<long> walked = [];
        InvestmentHistoryCursor? cursor = null;
        while (true)
        {
            var (items, hasMore) = await repository.GetHistoryPageByUser(_owner, 2, cursor?.TradeDate, cursor?.Id, cancellationToken: ct);
            walked.AddRange(items.Select(x => x.EntryId));
            if (!hasMore) break;
            cursor = InvestmentHistoryCursor.Create(items[^1].TradeDate, items[^1].EntryId);
        }

        Assert.Equal(NewestFirst(), walked);
        Assert.Contains(_dateBound, database.LastPageQuery, StringComparison.Ordinal);
    }

    private sealed class Database(AppDbContext context, LastQuery lastQuery, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;
        public string LastPageQuery => lastQuery.Text;

        public static async Task<Database> Create(string provider)
        {
            var ct = TestContext.Current.CancellationToken;
            var lastQuery = new LastQuery();
            var options = new DbContextOptionsBuilder<AppDbContext>().AddInterceptors(lastQuery);
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable("FM_SEARCH_POSTGRESQL_CONNECTION");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), "Set FM_SEARCH_POSTGRESQL_CONNECTION for disposable PostgreSql tests.");
                options.UseNpgsql(new DbConnectionStringBuilder { ConnectionString = connection, ["Database"] = $"fm_boundary_{Guid.NewGuid():N}" }.ConnectionString);
            }

            var context = new AppDbContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(ct);
            await context.Database.EnsureCreatedAsync(ct);
            if (provider == "PostgreSql")
            {
                // The rows need no currencies, bonds or users behind them.
                await context.Database.OpenConnectionAsync(ct);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", ct);
            }


            context.AssetListings.Add(new AssetListing
            {
                Id = 11,
                Ticker = "CSPX",
                Asset = new Asset { Id = 11, Name = "Fund" },
                ExchangeMic = "XNAS",
                ExchangeName = "Nasdaq",
                TradingCurrency = "USD"
            });
            for (var id = 1; id <= _entries; id++)
            {
                context.CurrencyEntries.Add(new CashEntry(id, DateOf(id), 1) { UserId = _owner, CurrencyId = 0, Description = "entry" });
                context.BondEntries.Add(new BondEntry(id, DateOf(id), 1, 7) { UserId = _owner });
                context.InvestmentTransactions.Add(new InvestmentTransaction
                {
                    EntryId = id,
                    UserId = _owner,
                    AssetListingId = 11,
                    TradeDate = DateOnly.FromDateTime(DateOf(id)),
                    Type = InvestmentTransactionType.Buy,
                    Quantity = 1,
                    UnitPrice = 1,
                    Currency = "USD"
                });
            }

            await context.SaveChangesAsync(ct);
            context.ChangeTracker.Clear();
            return new(context, lastQuery, provider == "PostgreSql");
        }

        public async Task<IReadOnlyList<(long Id, DateTime Date)>> History(string kind, OwnerHistoryQuery query)
        {
            var ct = TestContext.Current.CancellationToken;
            return kind switch
            {
                "Cash" => [.. (await new CashTransactionRepository(Context).GetHistory(_owner, query, ct)).Select(x => (x.EntryId, x.PostingDate))],
                "Bond" => [.. (await new BondTransactionRepository(Context).GetHistory(_owner, query, ct)).Select(x => (x.EntryId, x.PostingDate))],
                _ => [.. (await new InvestmentTransactionRepository(Context).GetHistoryByUser(_owner, query, ct))
                    .Select(x => (x.EntryId, x.TradeDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)))]
            };
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }

    /// <summary>Remembers the last query that read entries with a page limit.</summary>
    private sealed class LastQuery : DbCommandInterceptor
    {
        public string Text { get; private set; } = string.Empty;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("LIMIT", StringComparison.Ordinal)) Text = command.CommandText;

            return ValueTask.FromResult(result);
        }
    }
}