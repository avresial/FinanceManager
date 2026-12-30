using FinanceManager.Api.Migrations;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class AddBondRevisionMigrationTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task Upgrade_PreservesExistingBondAndRates_AndStartsRevisionAtZero(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), $"Docker is required for the {provider} migration test.");
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "PostgreSql")
            builder.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct), b => b.MigrationsAssembly("FinanceManager.Api"));
        else
            builder.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct), b => b.MigrationsAssembly("FinanceManager.Api"));
        await using AppDbContext context = new(builder.Options);
        // Earlier migrations contain PostgreSQL-only DDL.
        if (context.Database.IsNpgsql()) await context.GetService<IMigrator>().MigrateAsync(nameof(AddBondRevision), ct);
        else await context.Database.EnsureCreatedAsync(ct);

        var currency = await context.Currencies.FirstOrDefaultAsync(ct);
        if (currency is null) context.Currencies.Add(currency = new() { Id = 2, ShortName = "EUR", Symbol = "€" });
        BondDetails bond = new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31), [new() { DateValue = "2026-12-31", Rate = 0.01m }], currency);
        BondDetailsRepository repository = new(context);
        await repository.AddAsync(bond, ct);
        var original = bond.Version;
        bond.Revision = 7;
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var migration = new AddBondRevision { ActiveProvider = context.Database.ProviderName! };
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate([.. migration.DownOperations, .. migration.UpOperations]))
            await context.Database.ExecuteSqlRawAsync(command.CommandText, ct);

        var upgraded = await repository.GetByIdAsync(bond.Id, ct);
        Assert.NotNull(upgraded);
        Assert.Equal(0, upgraded.Revision);
        Assert.Equal(original, upgraded.Version);
        await repository.UpdateAsync(upgraded, ct);
        context.ChangeTracker.Clear();
        var saved = await repository.GetByIdAsync(bond.Id, ct);
        Assert.NotNull(saved);
        Assert.Equal(1, saved.Revision);
        Assert.NotEqual(original, saved.Version);
    }
}