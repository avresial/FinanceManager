using FinanceManager.Api.Migrations;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Runs the migration on a disposable PostgreSQL and SQL Server that already hold a price source, up, down and up again.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class AddMarketDataSymbolAskedPeriodMigrationTests
{
    private const string _previous = "AddBondEntryBondForeignKey";
    private const string _migration = "AddMarketDataSymbolAskedPeriod";

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ExistingSourceStartsAsNeverAsked_AndKeepsWhatIsRecordedUntilItsSymbolChanges(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} migration test.");
        var containerName = $"fm-asked-period-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            var options = builder.Options;

            // The migration history starts with PostgreSQL-only DDL, so SQL Server starts from the current model instead.
            await using (AppDbContext context = new(options))
            {
                if (context.Database.IsNpgsql()) await context.GetService<IMigrator>().MigrateAsync(_migration, ct);
                else await context.Database.EnsureCreatedAsync(ct);
            }
            var id = await AddSource(options, ct);

            await Apply(options, up: false, ct);
            await Apply(options, up: true, ct);
            var migrated = await Read(options, id, ct);
            Assert.Null(migrated.PricesAskedFrom);
            Assert.Null(migrated.PricesAskedAt);

            var from = new DateOnly(2026, 1, 5);
            var askedAt = new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);
            await using (AppDbContext context = new(options))
                await new MarketDataSymbolRepository(context).RecordPricesAsked(id, from, askedAt, ct);
            // Neither a failure nor a successful request for another period changes what is remembered.
            await using (AppDbContext context = new(options))
                await new MarketDataSymbolRepository(context).RecordFetchResult(id, null, "failed", ct);
            await using (AppDbContext context = new(options))
                await new MarketDataSymbolRepository(context).RecordFetchResult(id, askedAt.AddDays(1), null, ct);
            await Edit(options, id, x => x.ProviderExchangeCode = "TST", ct);
            var recorded = await Read(options, id, ct);
            Assert.Equal((from, askedAt), (recorded.PricesAskedFrom, recorded.PricesAskedAt));

            await Edit(options, id, x => x.Symbol = "OTHER", ct);
            var edited = await Read(options, id, ct);
            Assert.Null(edited.PricesAskedFrom);
            Assert.Null(edited.PricesAskedAt);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    private static async Task Apply(DbContextOptions<AppDbContext> options, bool up, CancellationToken ct)
    {
        await using AppDbContext context = new(options);
        if (context.Database.IsNpgsql())
        {
            await context.GetService<IMigrator>().MigrateAsync(up ? _migration : _previous, ct);
            return;
        }

        var migration = new AddMarketDataSymbolAskedPeriod { ActiveProvider = context.Database.ProviderName! };
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(up ? migration.UpOperations : migration.DownOperations))
            await context.Database.ExecuteSqlRawAsync(command.CommandText, ct);
    }

    private static async Task<long> AddSource(DbContextOptions<AppDbContext> options, CancellationToken ct)
    {
        await using AppDbContext context = new(options);
        MarketDataSymbol symbol = new() { Provider = MarketDataProvider.TwelveData, Symbol = "TEST" };
        context.Assets.Add(new Asset
        {
            Name = "Test asset",
            Type = AssetType.Stock,
            Listings = [new() { Ticker = "TEST", ExchangeName = "Test exchange", PriceMultiplier = 1m, MarketDataSymbols = [symbol] }]
        });
        await context.SaveChangesAsync(ct);
        return symbol.Id;
    }

    private static async Task Edit(DbContextOptions<AppDbContext> options, long id, Action<MarketDataSymbol> change, CancellationToken ct)
    {
        await using AppDbContext context = new(options);
        var repository = new MarketDataSymbolRepository(context);
        var symbol = await repository.Get(id, ct);
        change(symbol!);
        Assert.True(await repository.Update(symbol!, ct));
    }

    private static async Task<MarketDataSymbol> Read(DbContextOptions<AppDbContext> options, long id, CancellationToken ct)
    {
        await using AppDbContext context = new(options);
        return await context.MarketDataSymbols.AsNoTracking().SingleAsync(x => x.Id == id, ct);
    }
}