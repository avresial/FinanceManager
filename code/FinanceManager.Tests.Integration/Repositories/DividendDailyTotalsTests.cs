using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Infrastructure.Features.Portfolio.Dividends.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceManager.Tests.Integration.Repositories;

[Trait("Category", "Integration")]
public class DividendDailyTotalsTests
{
    [Theory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    public async Task DailyTotals_GroupOnlyOwnersPaymentsInsideInclusiveDates(string provider)
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.SkipUnless(await SharedDatabaseServers.DockerAvailable(ct), $"Docker is required for {provider}.");
        var options = new DbContextOptionsBuilder<AppDbContext>();
        if (provider == "PostgreSql") options.UseNpgsql(await SharedDatabaseServers.NewPostgresDatabase(ct));
        else options.UseSqlServer(await SharedDatabaseServers.NewSqlServerDatabase(ct));
        await using var db = new AppDbContext(options.Options);
        await db.Database.EnsureCreatedAsync(ct);
        var listing = new AssetListing { Asset = new Asset { Name = "Fund", Type = AssetType.ETF }, Ticker = "ABC" };
        var first = new DateOnly(2026, 1, 1);
        DividendPayment Payment(int owner, int offset, string code, decimal amount) => new()
        {
            UserId = owner,
            AssetListing = listing,
            PaymentDate = first.AddDays(offset),
            Amount = amount,
            Currency = code
        };
        db.AddRange(Payment(1, -1, "USD", 100), Payment(1, 0, "USD", 2.12345678m), Payment(1, 0, "USD", 3),
            Payment(1, 0, "PLN", 4), Payment(1, 1, "USD", 5), Payment(2, 0, "USD", 99), Payment(1, 2, "USD", 66));
        await db.SaveChangesAsync(ct);

        var rows = await new DividendPaymentRepository(db).GetDailyTotals(1, first, first.AddDays(1), ct);
        Assert.Equal(3, rows.Count);
        Assert.Contains(new DividendDay(first, "USD", 5.12345678m, 2), rows);
        Assert.Contains(new DividendDay(first, "PLN", 4, 1), rows);
        Assert.Contains(new DividendDay(first.AddDays(1), "USD", 5, 1), rows);
    }
}