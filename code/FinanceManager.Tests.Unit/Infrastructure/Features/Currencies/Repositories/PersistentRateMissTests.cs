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

        async Task<CurrencyExchangeRateResult> ReadAsync(bool addRate = false)
        {
            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
            services.AddCurrenciesApplication();
            services.RemoveAll<ICurrencyExchangeRateProvider>();
            services.AddSingleton(provider.Object);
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

        await ReadAsync();
        await ReadAsync();
        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await ReadAsync(addRate: true));
        provider.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, ct), Times.Exactly(expectedCalls));
    }
}