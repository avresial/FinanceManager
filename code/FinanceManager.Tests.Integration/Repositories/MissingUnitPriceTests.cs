using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Transactions.Investments.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Transactions;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class MissingUnitPriceTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    [InlineData("Sqlite")]
    [InlineData("InMemory")]
    public async Task SavesOnlyUnchangedTradesAndIsolatesOverflow(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        await using var connection = new SqliteConnection("DataSource=:memory:");
        if (provider == "InMemory")
            builder.UseInMemoryDatabase(Guid.NewGuid().ToString());
        else if (provider == "Sqlite")
        {
            await connection.OpenAsync(ct);
            builder.UseSqlite(connection);
        }
        else
        {
            Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), $"Docker is required for {provider}.");
            if (provider == "PostgreSql")
                builder.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct), b => b.MigrationsAssembly("FinanceManager.Api")).UseOpenIddict();
            else
                builder.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));
        }

        await using var context = new AppDbContext(builder.Options);
        if (context.Database.IsNpgsql()) await context.Database.MigrateAsync(ct);
        else await context.Database.EnsureCreatedAsync(ct);

        var owner = new UserDto { Login = "owner", Password = "x", CreationDate = DateTime.UtcNow };
        var other = new UserDto { Login = "other", Password = "x", CreationDate = DateTime.UtcNow };
        var listing = new AssetListing { Asset = new Asset { Name = "Fund" }, Ticker = "SYN", ExchangeMic = "XTST", ExchangeName = "Test", TradingCurrency = "USD" };
        context.AddRange(owner, other, listing);
        await context.SaveChangesAsync(ct);

        var trades = Enumerable.Range(0, 10).Select(i => new InvestmentTransaction
        {
            UserId = i == 1 ? other.Id : owner.Id,
            AssetListingId = listing.Id,
            Currency = "USD",
            TradeDate = new DateOnly(2024, 6, 7),
            UnitPrice = i == 5 ? 42m : 0m,
            Quantity = 1m,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        }).ToArray();
        context.AddRange(trades);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        // Simulate stale copies of the saved rows.
        trades[1].UserId = owner.Id;
        trades[2].AssetListingId++;
        trades[3].Currency = "EUR";
        trades[4].TradeDate = trades[4].TradeDate.AddDays(1);
        trades[5].UnitPrice = 0m;
        var repository = new InvestmentTransactionRepository(context);
        var saved = await repository.SetMissingUnitPrices(owner.Id,
            [.. trades.Take(6).Select(t => (t, 10m))], ct).ToListAsync(ct);
        Assert.Equal(trades[0].EntryId, Assert.Single(saved));

        var mixed = await repository.SetMissingUnitPrices(owner.Id, [(trades[6], decimal.MaxValue), (trades[7], 20m)], ct).ToListAsync(ct);
        Assert.Equal(trades[7].EntryId, Assert.Single(mixed));
        var prices = await context.InvestmentTransactions.AsNoTracking().ToDictionaryAsync(t => t.EntryId, t => t.UnitPrice, ct);
        Assert.Equal([10m, 0m, 0m, 0m, 0m, 42m, 0m, 20m, 0m, 0m], trades.Select(t => prices[t.EntryId]));

        if (!context.Database.IsRelational()) return;
        if (context.Database.IsNpgsql())
        {
            await context.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "InvestmentTransactions" ADD CONSTRAINT "RejectPrice" CHECK ("UnitPrice" <> 99)
                """, ct);
            var partial = await repository.SetMissingUnitPrices(owner.Id, [(trades[6], 99m), (trades[9], 15m), (trades[8], 0.000000001m)], ct).ToListAsync(ct);
            Assert.Equal(trades[9].EntryId, Assert.Single(partial));

            using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
            var ambient = await repository.SetMissingUnitPrices(owner.Id, [(trades[6], decimal.MaxValue), (trades[8], 40m)], ct).ToListAsync(ct);
            Assert.Equal(trades[8].EntryId, Assert.Single(ambient));
        }

        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        var inside = await repository.SetMissingUnitPrices(owner.Id, [(trades[6], decimal.MaxValue), (trades[5], 30m), (trades[8], 40m)], ct).ToListAsync(ct);
        Assert.Equal(trades[8].EntryId, Assert.Single(inside));
        await transaction.RollbackAsync(ct);
        Assert.Equal(0m, await context.InvestmentTransactions.Where(t => t.EntryId == trades[8].EntryId).Select(t => t.UnitPrice).SingleAsync(ct));
    }
}