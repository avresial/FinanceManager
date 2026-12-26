using FinanceManager.Api.Migrations;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class AddExchangeRateMissesMigrationTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ConcurrentWritesSurviveAndRollbackClearsOnlyTheCache(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(ct), $"Docker is required for the {provider} migration test.");
        var name = $"fm-rate-misses-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql")
                builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(name, ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            else
                builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(name, ct), b => b.MigrationsAssembly("FinanceManager.Api"));

            await using var first = new AppDbContext(builder.Options);
            await using var second = new AppDbContext(builder.Options);
            var migration = new AddExchangeRateMisses { ActiveProvider = first.Database.ProviderName! };
            async Task Apply(bool up)
            {
                var generator = first.GetService<IMigrationsSqlGenerator>();
                foreach (var command in generator.Generate(up ? migration.UpOperations : migration.DownOperations))
                    await first.Database.ExecuteSqlRawAsync(command.CommandText, ct);
            }

            // Start from a database that already has the migration merged before this one.
            var migrator = first.GetService<IMigrator>();
            if (first.Database.IsNpgsql()) await migrator.MigrateAsync(nameof(AddMissingPriceDecisions), ct);
            else
            {
                // The migration history starts with PostgreSQL-only DDL, so SQL Server starts from the current model instead.
                await first.Database.EnsureCreatedAsync(ct);
                await Apply(false);
                var history = first.GetService<IHistoryRepository>();
                await first.Database.ExecuteSqlRawAsync(history.GetCreateScript(), ct);
                foreach (var id in first.Database.GetMigrations().TakeWhile(id => !id.EndsWith($"_{nameof(AddExchangeRateMisses)}", StringComparison.Ordinal)))
                    await first.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "10.0.0")), ct);
            }
            Assert.EndsWith($"_{nameof(AddMissingPriceDecisions)}", (await first.Database.GetAppliedMigrationsAsync(ct)).Last());

            await migrator.MigrateAsync(nameof(AddExchangeRateMisses), ct);
            var day = DateTime.UtcNow.Date.AddDays(-30);
            var repository = new ExchangeRateRepository(first);
            await repository.AddConfirmedMisses("EUR", "PLN", [day.AddDays(1), day.AddDays(2)], ct);
            await first.ExchangeRateMisses.ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.ConfirmedAtUtc, day.AddDays(-121)), ct);
            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(4), ct));

            await Task.WhenAll(
                repository.AddConfirmedMisses("EUR", "PLN", [day, day.AddDays(1), day.AddDays(3)], ct),
                new ExchangeRateRepository(second).AddConfirmedMisses("EUR", "PLN", [day.AddDays(1), day.AddDays(3), day.AddDays(4)], ct));
            Assert.Equal(5, await first.ExchangeRateMisses.CountAsync(ct));
            var confirmed = await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(4), ct);
            Assert.Equal([day, day.AddDays(1), day.AddDays(3), day.AddDays(4)], confirmed.Order());

            await Apply(false);
            await Apply(true);
            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(2), ct));
        }
        finally
        {
            await DisposableDatabaseServer.Remove(name);
        }
    }
}