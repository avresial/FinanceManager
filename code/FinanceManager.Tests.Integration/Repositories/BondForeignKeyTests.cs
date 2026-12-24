using FinanceManager.Api.Features.Transactions.Bonds.Controllers;
using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>The database keeps a bond and its transactions together, also when both change at the same moment.</summary>
[Trait("Category", "Integration")]
public sealed class BondForeignKeyTests
{
    private const string _previous = "AddRecurringSubscriptionCurrency";
    private const string _migration = "AddBondEntryBondForeignKey";
    private const int _owner = 7;
    private const int _missingBond = 999;
    private DbContextOptions<AppDbContext> _options = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public Task FirstPurchaseDuringDeletion_NeverLosesItsBond(string provider) => WithDatabase(provider, async isPostgres =>
    {
        await using (AppDbContext setup = new(_options)) await setup.Database.EnsureCreatedAsync(Ct);
        var bond = await AddBond();

        // The purchase is saved after the deletion has looked for transactions and before it removes the bond.
        Task<bool>? purchase = null;
        await using AppDbContext deleting = new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(new BeforeSaving(async () =>
        {
            TaskCompletionSource inserting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            purchase = Task.Run(() => Purchase(bond.Id, inserting), Ct);
            await inserting.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            // PostgreSQL lets the purchase finish. SQL Server makes it wait for the deletion.
            if (isPostgres) await purchase;
            else Assert.NotSame(purchase, await Task.WhenAny(purchase, Task.Delay(500, Ct)));
        })).Options);
        BondDetailsRepository repository = new(deleting);
        var result = await new BondDetailsController(repository, new BondService(repository)).Delete(bond.Id, bond.Version, Ct);

        await using AppDbContext reading = new(_options);
        if (isPostgres)
        {
            Assert.True(await purchase!);
            Assert.Equal("This bond has transactions, so it can't be deleted.", Assert.IsType<ConflictObjectResult>(result).Value);
            Assert.True(await reading.Bonds.AnyAsync(b => b.Id == bond.Id, Ct));
        }
        else
        {
            Assert.IsType<NoContentResult>(result);
            await Assert.ThrowsAsync<UnknownBondException>(() => purchase!);
            Assert.False(await reading.BondEntries.AnyAsync(Ct));
        }
    });

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public Task Migration_KeepsTransactionsWithoutBond_AndProtectsTheOthers(string provider) => WithDatabase(provider, async isPostgres =>
    {
        await using AppDbContext context = new(_options);
        var migrator = context.GetService<IMigrator>();
        // The migration history starts with PostgreSQL-only DDL, so SQL Server gets the current model and only this migration's own steps.
        if (isPostgres) await migrator.MigrateAsync(_previous, Ct);
        else
        {
            await context.Database.EnsureCreatedAsync(Ct);
            await Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.DownOperations);
        }
        var bond = await AddBond();
        Assert.True(await Purchase(bond.Id));
        await Apply();
        Assert.True(await CoversAllRows());

        await Revert();
        Assert.True(await Purchase(_missingBond));
        await Apply();
        Assert.False(await CoversAllRows());

        // The old transaction is untouched and can still be edited and deleted.
        BondEntryRepository entries = new(context);
        var orphan = await context.BondEntries.AsNoTracking().SingleAsync(e => e.BondDetailsId == _missingBond, Ct);
        Assert.Equal(3m, orphan.ValueChange);
        orphan.Description = "edited";
        Assert.True(await entries.UpdateByOwner(_owner, orphan, Ct));

        // New and changed transactions need a bond. A refused one does not stop the next.
        await Assert.ThrowsAsync<UnknownBondException>(() => entries.Add(Entry(_missingBond), Ct));
        Assert.True(await entries.Add(Entry(bond.Id), Ct));
        var valid = await context.BondEntries.AsNoTracking().FirstAsync(e => e.BondDetailsId == bond.Id, Ct);
        valid.BondDetailsId = _missingBond;
        await Assert.ThrowsAsync<UnknownBondException>(() => entries.UpdateByOwner(_owner, valid, Ct));
        var refused = await Assert.ThrowsAsync<BondChangeRefusedException>(() => new BondDetailsRepository(context).DeleteAsync(bond.Id, Ct));
        Assert.Equal("This bond has transactions, so it can't be deleted.", refused.Message);
        Assert.True(await entries.DeleteByOwner(_owner, orphan.EntryId, Ct));

        Task Apply() => isPostgres
            ? migrator.MigrateAsync(_migration, Ct)
            : Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.UpOperations);

        Task Revert() => isPostgres
            ? migrator.MigrateAsync(_previous, Ct)
            : Run(new Api.Migrations.AddBondEntryBondForeignKey { ActiveProvider = context.Database.ProviderName! }.DownOperations);

        async Task Run(IReadOnlyList<MigrationOperation> operations)
        {
            foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(operations))
                await context.Database.ExecuteSqlRawAsync(command.CommandText, Ct);
        }

        Task<bool> CoversAllRows() => context.Database.SqlQueryRaw<bool>(isPostgres
            ? """SELECT convalidated AS "Value" FROM pg_constraint WHERE conname = 'FK_BondEntries_Bonds_BondDetailsId'"""
            : "SELECT CAST(1 - is_not_trusted AS bit) AS [Value] FROM sys.foreign_keys WHERE name = 'FK_BondEntries_Bonds_BondDetailsId'").SingleAsync(Ct);
    });

    private async Task WithDatabase(string provider, Func<bool, Task> test)
    {
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(Ct), $"Docker is required for the {provider} bond test.");
        var containerName = $"fm-bond-key-{Guid.NewGuid():N}";
        try
        {
            var isPostgres = provider == "PostgreSql";
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (isPostgres) builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, Ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            else builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, Ct), b => b.MigrationsAssembly("FinanceManager.Api"));
            _options = builder.Options;
            await test(isPostgres);
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    private async Task<BondDetails> AddBond()
    {
        await using AppDbContext context = new(_options);
        var currency = await context.Currencies.FirstOrDefaultAsync(Ct);
        if (currency is null) context.Currencies.Add(currency = new() { Id = 2, ShortName = "EUR", Symbol = "€" });
        BondDetails bond = new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31), [new() { DateValue = "2026-12-31", Rate = 0.01m }], currency);
        await new BondDetailsRepository(context).AddAsync(bond, Ct);
        return bond;
    }

    private async Task<bool> Purchase(int bondId, TaskCompletionSource? inserting = null)
    {
        await using AppDbContext context = new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(new BeforeSaving(() =>
        {
            inserting?.SetResult();
            return Task.CompletedTask;
        })).Options);
        return await new BondEntryRepository(context).Add(Entry(bondId), Ct);
    }

    private static BondEntry Entry(int bondId) => new(0, new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), 3m, bondId) { UserId = _owner };

    private sealed class BeforeSaving(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}