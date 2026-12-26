using FinanceManager.Api.Features.Transactions.Bonds.Controllers;
using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

/// <summary>Two administrators change the same bond at once: the database refuses one of them, and the API says so with a 409.</summary>
[Trait("Category", "Integration")]
[Collection(DisposableDatabaseServer.CollectionName)]
public sealed class ConcurrentBondChangeTests
{
    private DbContextOptions<AppDbContext> _options = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task ChangeThatCollides_IsRefused(string provider)
    {
        Assert.SkipUnless(await DisposableDatabaseServer.DockerAvailable(Ct), $"Docker is required for the {provider} bond test.");
        var containerName = $"fm-bond-change-{Guid.NewGuid():N}";
        try
        {
            var builder = new DbContextOptionsBuilder<AppDbContext>();
            if (provider == "PostgreSql") builder.UseNpgsql(await DisposableDatabaseServer.StartPostgres(containerName, Ct));
            else builder.UseSqlServer(await DisposableDatabaseServer.StartSqlServer(containerName, Ct));
            _options = builder.Options;
            await using (AppDbContext context = new(_options))
            {
                await context.Database.EnsureCreatedAsync(Ct);
                context.Currencies.Add(new() { Id = 2, ShortName = "EUR", Symbol = "€" });
                await context.SaveChangesAsync(Ct);
            }

            var isPostgres = provider == "PostgreSql";
            await Collide(isPostgres, (bonds, bond) => bonds.RemoveCalculationMethod(bond.Id, bond.CalculationMethods[1].Id, bond.Version, Ct));
            await Collide(isPostgres, (bonds, bond) => bonds.AddCalculationMethod(bond.Id, new() { DateValue = "2028-12-31", Rate = 0.03m }, bond.Version, Ct));
            await Collide(isPostgres, (bonds, bond) => bonds.UpdateCalculationMethod(bond.Id, bond.CalculationMethods[1].Id, new() { DateValue = "2027-12-31", Rate = 0.03m }, bond.Version, Ct));
            await Collide(isPostgres, (bonds, bond) => bonds.Update(new(bond.Id, "Larch 39", "Alder Basin", 100), bond.Version, Ct));
            await Collide(isPostgres, (bonds, bond) => bonds.Delete(bond.Id, bond.Version, Ct));
        }
        finally
        {
            await DisposableDatabaseServer.Remove(containerName);
        }
    }

    // Another administrator removes the first rate after this change has read the bond and before it is saved.
    private async Task Collide(bool isPostgres, Func<BondDetailsController, BondDetails, Task<IActionResult>> change)
    {
        var bond = await AddBond();
        Task<IActionResult>? other = null;
        TaskCompletionSource otherHasRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var otherContext = CreateContext(() =>
        {
            otherHasRead.SetResult();
            return Task.CompletedTask;
        });
        await using var context = CreateContext(async () =>
        {
            other = Task.Run(() => CreateController(otherContext).RemoveCalculationMethod(bond.Id, bond.CalculationMethods[0].Id, bond.Version, Ct), Ct);
            // PostgreSQL lets the other change finish. SQL Server makes both wait for what the other has read, until it sees the deadlock.
            await (isPostgres ? (Task)other : Task.WhenAny(otherHasRead.Task, other));
        });
        IActionResult[] results = [await change(CreateController(context), bond), await other!];

        var refused = Assert.Single(results.OfType<ConflictObjectResult>());
        Assert.Equal("Another change was made at the same moment. Check the bond and try again.", refused.Value);
        if (isPostgres) Assert.Same(results[0], refused);

        await using AppDbContext reading = new(_options);
        var stored = await new BondDetailsRepository(reading).GetByIdAsync(bond.Id, Ct);
        Assert.True(stored is null || stored.CalculationMethods.Count > 0);
    }

    private async Task<BondDetails> AddBond()
    {
        await using AppDbContext context = new(_options);
        var currency = await context.Currencies.FirstAsync(Ct);
        BondDetails bond = new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31),
            [new() { DateValue = "2026-12-31", Rate = 0.01m }, new() { DateValue = "2027-12-31", Rate = 0.02m }], currency);
        await new BondDetailsRepository(context).AddAsync(bond, Ct);
        return bond;
    }

    private AppDbContext CreateContext(Func<Task> beforeSaving) =>
        new(new DbContextOptionsBuilder<AppDbContext>(_options).AddInterceptors(new BeforeSaving(beforeSaving)).Options);

    private static BondDetailsController CreateController(AppDbContext context)
    {
        BondDetailsRepository repository = new(context);
        return new(repository, new BondService(repository));
    }

    private sealed class BeforeSaving(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}