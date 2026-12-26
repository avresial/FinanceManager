using FinanceManager.Api.Migrations;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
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
            Migration migration = new AddExchangeRateMisses { ActiveProvider = first.Database.ProviderName! };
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
            await first.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO \"ExchangeRateMisses\" (\"FromCurrency\", \"ToCurrency\", \"Date\", \"ConfirmedAtUtc\") VALUES ('EUR', 'PLN', {day}, {DateTime.UtcNow})", ct);
            await migrator.MigrateAsync(nameof(AddRateProviderFingerprint), ct);
            var repository = new ExchangeRateRepository(first);
            Assert.Null((await first.ExchangeRateMisses.SingleAsync(ct)).ProviderFingerprint);
            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day, "current", ct));
            await repository.AddConfirmedMisses("EUR", "PLN", [day.AddDays(1), day.AddDays(2)], "current", ct);
            await first.ExchangeRateMisses.ExecuteUpdateAsync(
                setters => setters.SetProperty(x => x.ConfirmedAtUtc, day.AddDays(-121)), ct);
            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(4), "current", ct));

            await Task.WhenAll(
                repository.AddConfirmedMisses("EUR", "PLN", [day, day.AddDays(1), day.AddDays(3)], "current", ct),
                new ExchangeRateRepository(second).AddConfirmedMisses("EUR", "PLN", [day.AddDays(1), day.AddDays(3), day.AddDays(4)], "current", ct));
            Assert.Equal(5, await first.ExchangeRateMisses.CountAsync(ct));
            var confirmed = await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(4), "current", ct);
            Assert.Equal([day, day.AddDays(1), day.AddDays(3), day.AddDays(4)], confirmed.Order());

            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(4), "other", ct));
            var raceDay = day.AddDays(5);
            await Task.WhenAll(
                repository.AddConfirmedMisses("EUR", "PLN", [raceDay], "current", ct),
                new ExchangeRateRepository(second).AddConfirmedMisses("EUR", "PLN", [raceDay], "other", ct));
            var current = await repository.GetConfirmedMisses("EUR", "PLN", raceDay, raceDay, "current", ct);
            var other = await repository.GetConfirmedMisses("EUR", "PLN", raceDay, raceDay, "other", ct);
            Assert.Single(current.Concat(other));

            migration = new AddRateProviderFingerprint { ActiveProvider = first.Database.ProviderName! };
            await Apply(false);
            Assert.Equal(6, await first.ExchangeRateMisses.CountAsync(ct));
            await Apply(true);
            Assert.Empty(await repository.GetConfirmedMisses("EUR", "PLN", day, day.AddDays(2), "current", ct));
        }
        finally
        {
            await DisposableDatabaseServer.Remove(name);
        }
    }
}