using FinanceManager.Application.Currencies;
using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Currencies.Repositories;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public sealed class PersistentRateMissTests
{
    [Fact]
    public async Task OverlappingWritesKeepBothBatchesAndDirection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        await using var first = new AppDbContext(options);
        await using var second = new AppDbContext(options);
        await first.Database.EnsureCreatedAsync(ct);
        var day = DateTime.UtcNow.Date.AddDays(-30);
        var repository = new ExchangeRateRepository(second);

        // Both readers saw an empty range before the first writer committed.
        await new ExchangeRateRepository(first).AddConfirmedMisses("USD", "PLN", [day, day.AddDays(1)], ct);
        await repository.AddConfirmedMisses("usd", "pln", [day.AddDays(1), day.AddDays(2)], ct);

        var stored = await repository.GetConfirmedMisses("USD", "PLN", day, day.AddDays(2), ct);
        Assert.Equal([day, day.AddDays(1), day.AddDays(2)], stored.Order());
        Assert.Empty(await repository.GetConfirmedMisses("PLN", "USD", day, day.AddDays(2), ct));
    }

    [Fact]
    public void DatesConfirmedTogetherExpireAcrossSixtyOneDays()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var misses = Enumerable.Range(1, 61)
            .Select(i => new ExchangeRateMiss("EUR", "PLN", now.AddDays(-365 - i), now)).ToList();

        for (var age = 59; age <= 120; age++)
            Assert.Equal(120 - age, misses.Count(miss => miss.IsValidAt(now.AddDays(age))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpiredMissIsRenewedOrReplacedByAStoredRate(bool found)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = DateTime.UtcNow.Date.AddDays(-365);
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var provider = new Mock<ICurrencyExchangeRateProvider>();
        var status = found ? CurrencyExchangeRateProviderStatus.Success : CurrencyExchangeRateProviderStatus.NotFound;
        provider.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, ct))
            .ReturnsAsync([(day, new CurrencyExchangeRateProviderResult(status, found ? 4m : null))]);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync(ct);
        db.ExchangeRateMisses.Add(new ExchangeRateMiss("USD", "PLN", day, DateTime.UtcNow.AddDays(-121)));
        await db.SaveChangesAsync(ct);

        for (var restart = 0; restart < 2; restart++)
        {
            var result = await ReadRateAsync(connection, provider.Object, day, ct);
            if (found) Assert.Equal(new CurrencyExchangeRateResult.Success(4m), result);
            else Assert.IsType<CurrencyExchangeRateResult.NotFound>(result);
        }
        provider.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, ct), Times.Once);
    }

    [Fact]
    public async Task GuestDatabaseUsesOnlyMemoryCache()
    {
        await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        Assert.False(new ExchangeRateRepository(context).SupportsPersistentMisses);
    }

    [Theory]
    [InlineData(CurrencyExchangeRateProviderStatus.NotFound, 8, 1)]
    [InlineData(CurrencyExchangeRateProviderStatus.NotFound, 7, 2)]
    [InlineData(CurrencyExchangeRateProviderStatus.NotFound, 0, 2)]
    [InlineData(CurrencyExchangeRateProviderStatus.Failed, 30, 2)]
    [InlineData(CurrencyExchangeRateProviderStatus.NotYetPublished, 30, 2)]
    public async Task OnlyConfirmedOldMissesSurviveRestartAndStoredRatesStillWin(
        CurrencyExchangeRateProviderStatus status, int age, int expectedCalls)
    {
        var ct = TestContext.Current.CancellationToken;
        var day = DateTime.UtcNow.Date.AddDays(-age);
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var provider = new Mock<ICurrencyExchangeRateProvider>();
        provider.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, ct))
            .ReturnsAsync([(day, new CurrencyExchangeRateProviderResult(status))]);

        await ReadRateAsync(connection, provider.Object, day, ct);
        await ReadRateAsync(connection, provider.Object, day, ct);
        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await ReadRateAsync(connection, provider.Object, day, ct, addRate: true));
        provider.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, ct), Times.Exactly(expectedCalls));
    }

    private static async Task<CurrencyExchangeRateResult> ReadRateAsync(SqliteConnection connection, ICurrencyExchangeRateProvider provider, DateTime day, CancellationToken ct, bool addRate = false)
    {
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
        services.AddCurrenciesApplication();
        services.RemoveAll<ICurrencyExchangeRateProvider>();
        services.AddSingleton(provider);
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(ct);
        if (addRate)
            await sp.GetRequiredService<IExchangeRateRepository>().Add("USD", "PLN", day, 4m, ct);
        var results = await sp.GetRequiredService<ICurrencyExchangeRateSource>()
            .ResolveAsync(DefaultCurrency.USD, DefaultCurrency.PLN, [day], false, ct);
        return results[day].Result;
    }
}