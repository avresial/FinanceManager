using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Cash.Repositories;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public class TransactionLogSearchTests
{
    private static readonly DateTime _day = new(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    public async Task OwnerSearchAppliesRangeAndCursorBeforeTake(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        if (stream == "Currency")
        {
            context.CurrencyEntries.AddRange(
                new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 0, ContractorDetails = null },
                new CashEntry(2, _day, 1) { UserId = 1, CurrencyId = 0 },
                new CashEntry(3, _day, 1) { UserId = 1, CurrencyId = 0, ContractorDetails = "MiXeD shop" },
                new CashEntry(4, _day, 1) { UserId = 1, CurrencyId = 0, Description = "MIXED purchase" },
                new CashEntry(5, _day, 1) { UserId = 1, CurrencyId = 0, Description = "other" },
                new CashEntry(6, _day.AddDays(1), 1) { UserId = 1, CurrencyId = 0, Description = "mixed" },
                new CashEntry(7, _day, 1) { UserId = 999, CurrencyId = 0, Description = "mixed" });
        }
        else if (stream == "Bond")
        {
            context.Bonds.Add(new BondDetails("MiXeD Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
            context.BondEntries.AddRange(
                new BondEntry(1, _day, 1, 99) { UserId = 1 }, new BondEntry(2, _day, 1, 99) { UserId = 1 },
                new BondEntry(3, _day, 1, 1) { UserId = 1 }, new BondEntry(4, _day, 1, 1) { UserId = 1 },
                new BondEntry(5, _day, 1, 99) { UserId = 1 }, new BondEntry(6, _day.AddDays(1), 1, 1) { UserId = 1 },
                new BondEntry(7, _day, 1, 1) { UserId = 999 });
        }
        else
        {
            context.AssetListings.AddRange(Listing(1, "MiXeD", "Other"), Listing(2, "OTHER", "MiXeD instrument"), Listing(3, "NONE", "Other"));
            context.InvestmentTransactions.AddRange(Trade(1, 1, 3), Trade(2, 2, 3), Trade(3, 1, 1), Trade(4, 1, 2), Trade(5, 1, 3), Trade(6, 1, 1, 1), Trade(7, 999, 1));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
        Assert.Equal(new long[] { 4L, 3L }, await Page(context, stream, 2, null, " mIxEd "));
        Assert.Empty(await Page(context, stream, 2, 3, "mixed"));
        Assert.Empty(await Page(context, stream, 2, null, "absent"));
        Assert.Equal(new long[] { 5L, 4L, 3L, 2L, 1L }, await Page(context, stream, 10, null, "  "));
        Assert.Empty(context.ChangeTracker.Entries());
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task BondSearchMatchesEntryDescriptionCaseInsensitively(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        context.Bonds.Add(new BondDetails("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
        context.BondEntries.AddRange(
            new BondEntry(1, _day, 1, 1) { UserId = 1, Description = "Quarterly Top-Up" },
            new BondEntry(2, _day, 1, 1) { UserId = 1 },
            new BondEntry(3, _day, 1, 1) { UserId = 1, Description = "something else" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new long[] { 1L }, await Page(context, "Bond", 10, null, " top-up "));
        // The bond name still matches every entry of that bond.
        Assert.Equal(new long[] { 3L, 2L, 1L }, await Page(context, "Bond", 10, null, "treasury"));
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task SearchTreatsWildcardCharactersLiterally(string provider)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        context.CurrencyEntries.AddRange(
            new CashEntry(1, _day, 1) { UserId = 1, CurrencyId = 0, Description = "100%_sale[one]" },
            new CashEntry(2, _day, 1) { UserId = 1, CurrencyId = 0, Description = "100xxsaleo" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new long[] { 1L }, await Page(context, "Currency", 10, null, "%_sale[one]"));
    }

    // Cash follows the sign of the amount and bonds the sign of the units change, so a zero entry is neither In nor Out;
    // a trade is In when it is a sale and Out when it is a purchase. The direction applies before the take and the cursor.
    [Theory]
    [InlineData("InMemory", "Currency")]
    [InlineData("InMemory", "Bond")]
    [InlineData("InMemory", "Investment")]
    [InlineData("Sqlite", "Currency")]
    [InlineData("Sqlite", "Bond")]
    [InlineData("Sqlite", "Investment")]
    [InlineData("PostgreSql", "Currency")]
    [InlineData("PostgreSql", "Bond")]
    [InlineData("PostgreSql", "Investment")]
    [InlineData("SqlServer", "Currency")]
    [InlineData("SqlServer", "Bond")]
    [InlineData("SqlServer", "Investment")]
    public async Task OwnerDirectionAppliesPerKindBeforeTakeAndCursor(string provider, string stream)
    {
        await using var database = await SearchDatabase.Create(provider);
        var context = database.Context;
        decimal[] values = [5m, -3m, 0m, 1m, -2m];
        if (stream == "Currency")
        {
            context.CurrencyEntries.AddRange(values.Select((value, i) => new CashEntry(i + 1, _day, value) { UserId = 1, CurrencyId = 0 }));
            context.CurrencyEntries.AddRange(new CashEntry(6, _day, -1) { UserId = 999, CurrencyId = 0 }, new CashEntry(7, _day, 1) { UserId = 999, CurrencyId = 0 });
        }
        else if (stream == "Bond")
        {
            context.Bonds.Add(new BondDetails("Treasury", "Issuer", new(2026, 1, 1), new(2036, 1, 1), []) { Id = 1 });
            context.BondEntries.AddRange(values.Select((value, i) => new BondEntry(i + 1, _day, value, 1) { UserId = 1 }));
            context.BondEntries.AddRange(new BondEntry(6, _day, -1, 1) { UserId = 999 }, new BondEntry(7, _day, 1, 1) { UserId = 999 });
        }
        else
        {
            // Sales are entries 1 and 4, purchases 2, 3 and 5; user 999 has one of each.
            context.AssetListings.Add(Listing(1, "ABC", "Asset"));
            context.InvestmentTransactions.AddRange(
                Trade(1, 1, 1, type: InvestmentTransactionType.Sell), Trade(2, 1, 1), Trade(3, 1, 1),
                Trade(4, 1, 1, type: InvestmentTransactionType.Sell), Trade(5, 1, 1),
                Trade(6, 999, 1), Trade(7, 999, 1, type: InvestmentTransactionType.Sell));
        }
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();

        long[] expectedOut = stream == "Investment" ? [5L, 3L, 2L] : [5L, 2L];
        Assert.Equal(new long[] { 4L, 1L }, await Page(context, stream, 10, null, null, TransactionFlow.In));
        Assert.Equal(expectedOut, await Page(context, stream, 10, null, null, TransactionFlow.Out));
        Assert.Equal(new long[] { 5L, 4L, 3L, 2L, 1L }, await Page(context, stream, 10, null, null, null));
        // One row at a time, the cursor walks only the requested direction.
        Assert.Equal(new long[] { 5L }, await Page(context, stream, 1, null, null, TransactionFlow.Out));
        Assert.Equal(new long[] { expectedOut[1] }, await Page(context, stream, 1, 5, null, TransactionFlow.Out));
        Assert.Equal(new long[] { 1L }, await Page(context, stream, 1, 4, null, TransactionFlow.In));
    }

    private static async Task<long[]> Page(AppDbContext context, string stream, int take, long? cursor, string? search, TransactionFlow? direction = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var query = new OwnerHistoryQuery(_day, _day, take, cursor.HasValue ? new(_day, cursor.Value, false) : null, Search: search, Direction: direction);
        return stream switch
        {
            "Currency" => [.. (await new CashTransactionRepository(context).GetHistory(1, query, ct)).Select(e => e.EntryId)],
            "Bond" => [.. (await new BondTransactionRepository(context).GetHistory(1, query, ct)).Select(e => e.EntryId)],
            _ => [.. (await new InvestmentTransactionRepository(context).GetHistoryByUser(1, query, ct)).Select(e => e.EntryId)]
        };
    }

    private static AssetListing Listing(long id, string ticker, string name) => new()
    {
        Id = id,
        Ticker = ticker,
        Asset = new Asset { Id = id, Name = name },
        ExchangeMic = "XWAR",
        ExchangeName = "Warsaw",
        TradingCurrency = "PLN"
    };

    private static InvestmentTransaction Trade(long id, int accountId, long listingId, int offset = 0,
        InvestmentTransactionType type = InvestmentTransactionType.Buy) => new()
        {
            EntryId = id,
            UserId = accountId == 999 ? 999 : 1,
            AssetListingId = listingId,
            TradeDate = DateOnly.FromDateTime(_day).AddDays(offset),
            Type = type,
            Quantity = 1,
            UnitPrice = 1,
            Currency = "PLN"
        };

    // Stable explicit IDs make the same ordering assertions usable on every provider.
    private sealed class SearchContext(DbContextOptions<AppDbContext> options) : AppDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<CashEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondEntry>().Property(e => e.EntryId).ValueGeneratedNever();
            modelBuilder.Entity<BondDetails>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<Asset>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<AssetListing>().Property(e => e.Id).ValueGeneratedNever();
            modelBuilder.Entity<InvestmentTransaction>().Property(e => e.EntryId).ValueGeneratedNever();
        }
    }

    // Relational cases own disposable databases. Foreign keys are disabled only in this fixture
    // so unrelated account/identity graphs do not obscure the repository query contract.
    private sealed class SearchDatabase(AppDbContext context, bool deleteDatabase) : IAsyncDisposable
    {
        public AppDbContext Context { get; } = context;

        public static async Task<SearchDatabase> Create(string provider)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "InMemory") options.UseInMemoryDatabase(Guid.NewGuid().ToString());
            else if (provider == "Sqlite") options.UseSqlite("Data Source=:memory:;Foreign Keys=False");
            else
            {
                var connection = Environment.GetEnvironmentVariable($"FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION");
                Assert.SkipUnless(!string.IsNullOrWhiteSpace(connection), $"Set FM_SEARCH_{provider.ToUpperInvariant()}_CONNECTION for disposable {provider} tests.");
                var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connection };
                builder["Database"] = $"fm_search_{Guid.NewGuid():N}";
                if (provider == "PostgreSql") options.UseNpgsql(builder.ConnectionString);
                else options.UseSqlServer(builder.ConnectionString);
            }
            var context = new SearchContext(options.Options);
            if (provider == "Sqlite") await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            if (provider == "PostgreSql")
            {
                await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
                await context.Database.ExecuteSqlRawAsync("SET session_replication_role = replica", TestContext.Current.CancellationToken);
            }
            if (provider == "SqlServer")
                await context.Database.ExecuteSqlRawAsync("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'", TestContext.Current.CancellationToken);
            return new SearchDatabase(context, provider is "PostgreSql" or "SqlServer");
        }

        public async ValueTask DisposeAsync()
        {
            if (deleteDatabase) await Context.Database.EnsureDeletedAsync(CancellationToken.None);
            await Context.DisposeAsync();
        }
    }
}