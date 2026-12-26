using FinanceManager.Api.Migrations;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class KeepPriceQuotesBySourceMigrationTests
{
    private static readonly DateTimeOffset _day = new(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrationPreservesRowsAndRejectsDuplicateKeys(bool postgres)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), "Docker is required to exercise the price indexes.");
        var container = $"fm-quote-sources-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (postgres)
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(container, ct), db => db.MigrationsAssembly("FinanceManager.Api"));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(container, ct), db => db.MigrationsAssembly("FinanceManager.Api"));

            await using AppDbContext context = new(builder.Options);
            if (postgres)
                await context.GetService<IMigrator>().MigrateAsync("AddMarketDataSymbolAskedPeriod", ct);
            else
            {
                // SQL Server's starting schema is created from the model because older migrations contain PostgreSQL DDL.
                await context.Database.EnsureCreatedAsync(ct);
                await ApplySqlServer(context, up: false, ct);
            }

            var first = new MarketDataSymbol { Symbol = "OLD", Provider = MarketDataProvider.AlphaVantage, IsEnabled = false };
            var second = new MarketDataSymbol { Symbol = "NEW", Provider = MarketDataProvider.AlphaVantage };
            var listing = new AssetListing { Ticker = "ABC", ExchangeName = "Test Exchange", MarketDataSymbols = [first, second] };
            context.Assets.Add(new Asset { Name = "Example asset", Type = AssetType.Stock, Listings = [listing] });
            await context.SaveChangesAsync(ct);

            PriceQuote Quote(long? source, DateTimeOffset day, decimal price, bool manual = false) => new()
            {
                AssetListingId = listing.Id,
                MarketDataSymbolId = source,
                Provider = manual ? MarketDataProvider.Manual : MarketDataProvider.AlphaVantage,
                QuoteType = manual ? PriceQuoteType.Manual : PriceQuoteType.EndOfDay,
                PriceTime = day,
                FetchedAt = _day,
                Currency = "USD",
                Price = price
            };

            context.PriceQuotes.AddRange(Quote(first.Id, _day, 10m), Quote(null, _day, 12m, manual: true), Quote(null, _day.AddDays(-1), 9m));
            await context.SaveChangesAsync(ct);
            var original = await ReadQuotes(context, ct);

            await Migrate(context, up: true, ct);
            Assert.Equal(original, await ReadQuotes(context, ct));

            context.PriceQuotes.Add(Quote(second.Id, _day, 11m));
            await context.SaveChangesAsync(ct);
            await Reject(Quote(first.Id, _day, 50m));
            await Reject(Quote(null, _day, 50m, manual: true));
            await Reject(Quote(null, _day.AddDays(-1), 50m));
            var withOverlap = await ReadQuotes(context, ct);

            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => Migrate(context, up: false, ct));
            Assert.Equal(withOverlap, await ReadQuotes(context, ct));
            await Reject(Quote(second.Id, _day, 50m));

            context.PriceQuotes.Remove(await context.PriceQuotes.SingleAsync(q => q.MarketDataSymbolId == second.Id, ct));
            await context.SaveChangesAsync(ct);
            await Migrate(context, up: false, ct);
            Assert.Equal(original, await ReadQuotes(context, ct));
            await Reject(Quote(second.Id, _day, 50m));

            async Task Reject(PriceQuote quote)
            {
                context.PriceQuotes.Add(quote);
                await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(ct));
                context.Entry(quote).State = EntityState.Detached;
            }
        }
        finally
        {
            await DisposableDatabaseServer.Remove(container);
        }
    }

    private static async Task<(long Id, long? Source, decimal Price)[]> ReadQuotes(AppDbContext context, CancellationToken ct)
    {
        var quotes = await context.PriceQuotes.AsNoTracking().OrderBy(q => q.Id)
            .Select(q => new { q.Id, q.MarketDataSymbolId, q.Price }).ToListAsync(ct);
        return [.. quotes.Select(q => (q.Id, q.MarketDataSymbolId, q.Price))];
    }

    private static Task Migrate(AppDbContext context, bool up, CancellationToken ct) =>
        context.Database.IsNpgsql()
            ? context.GetService<IMigrator>().MigrateAsync(up ? "KeepPriceQuotesBySource" : "AddMarketDataSymbolAskedPeriod", ct)
            : ApplySqlServer(context, up, ct);

    private static async Task ApplySqlServer(AppDbContext context, bool up, CancellationToken ct)
    {
        var migration = new KeepPriceQuotesBySource { ActiveProvider = context.Database.ProviderName! };
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(up ? migration.UpOperations : migration.DownOperations))
            await context.Database.ExecuteSqlRawAsync(command.CommandText, ct);
        await transaction.CommitAsync(ct);
    }
}