using FinanceManager.Application.Transactions.Bonds.Details;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Exceptions;
using FinanceManager.Infrastructure.Features.Transactions.Bonds.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public sealed class SqliteBondChangeTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"bond-changes-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task TwoRates_RemovedAtTheSameTime_LeaveOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        await context.Database.EnsureCreatedAsync(ct);
        Currency currency = new() { Id = 2, ShortName = "EUR", Symbol = "€" };
        context.Currencies.Add(currency);
        await context.SaveChangesAsync(ct);
        BondDetailsRepository repository = new(context);
        var id = await repository.AddAsync(new("Larch 38", "Alder Basin", new(2025, 1, 1), new(2025, 1, 31),
            [new() { DateValue = "2026-12-31", Rate = 0.01m }, new() { DateValue = "2027-12-31", Rate = 0.02m }], currency), ct);
        context.ChangeTracker.Clear();

        Task<BondDetails?>? second = null;
        await repository.InOneStepAsync(async () =>
        {
            var bond = (await repository.GetByIdAsync(id, ct))!;
            var (otherRateId, version) = (bond.CalculationMethods[1].Id, bond.Version);
            // Another administrator removes the other rate before this change is saved.
            second = Task.Run(async () =>
            {
                await using var other = CreateContext();
                return await new BondService(new BondDetailsRepository(other)).RemoveCalculationMethodAsync(id, version, otherRateId, ct);
            }, ct);
            await Task.WhenAny(second, Task.Delay(300, ct));
            bond.CalculationMethods.RemoveAt(0);
            return await repository.UpdateAsync(bond, ct);
        }, ct);

        await Assert.ThrowsAsync<BondChangeRefusedException>(() => second!);
        context.ChangeTracker.Clear();
        Assert.Equal("2027-12-31", Assert.Single((await repository.GetByIdAsync(id, ct))!.CalculationMethods).DateValue);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    // The second change waits for the first one's lock; on a busy machine that can take longer than SQLite's 30 seconds.
    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={_file};Default Timeout=120").Options);
}