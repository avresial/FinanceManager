using FinanceManager.Application.Currencies;
using FinanceManager.Application.Currencies.ExchangeRates;
using FinanceManager.Application.Shared.Options;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Infrastructure.Features.Currencies.Providers;
using FinanceManager.Infrastructure.Features.Currencies.Repositories;
using FinanceManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;
using System.Text;

namespace FinanceManager.Tests.Unit.Infrastructure.Features.Currencies.Repositories;

[Collection("Infrastructure")]
[Trait("Category", "Unit")]
public sealed class PersistentRateMissTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchedOffProviderStoresNoMissAndItsRateWinsAfterRestart(bool nbp)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var handler = nbp
            ? new AnswerHandler(HttpStatusCode.OK, "application/json", """{"rates":[{"effectiveDate":"2025-06-17","mid":4}]}""")
            : new AnswerHandler(HttpStatusCode.OK, "text/csv", """
                KEY,FREQ,CURRENCY,CURRENCY_DENOM,EXR_TYPE,EXR_SUFFIX,TIME_PERIOD,OBS_VALUE,OBS_STATUS
                EXR.D.PLN.EUR.SP00.A,D,PLN,EUR,SP00,A,2025-06-17,4,A
                """);
        ICurrencyExchangeRateProvider Provider(bool enabled) => nbp
            ? Nbp(handler, enabled)
            : new EcbCurrencyExchangeRateProvider(new HttpClient(handler), Options.Create(new EcbOptions { Enabled = enabled }), NullLogger<EcbCurrencyExchangeRateProvider>.Instance);
        var from = nbp ? DefaultCurrency.USD : new Currency(2, "EUR", "€");
        var day = new DateTime(2025, 6, 17, 0, 0, 0, DateTimeKind.Utc);

        await ReadRateAsync(connection, Provider(false), day, ct, from: from);

        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await ReadRateAsync(connection, Provider(true), day, ct, from: from));
        Assert.Equal(1, handler.CallCount);
    }

    [Theory]
    [InlineData(21, "USD", "PLN")] // Saturday
    [InlineData(17, "USD", "EUR")] // NBP serves PLN pairs only
    public async Task SwitchedOffProviderThatCannotAnswerDoesNotStopTheMissBeingStored(int dayOfMonth, string from, string to)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var day = new DateTime(2025, 6, dayOfMonth, 0, 0, 0, DateTimeKind.Utc);

        await ReadRateAsync(connection, Nbp(new AnswerHandler(HttpStatusCode.BadRequest, "text/plain", ""), enabled: false), day, ct,
            from: new Currency(1, from, from), to: new Currency(2, to, to));

        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        Assert.Single(await db.ExchangeRateMisses.ToListAsync(ct));
    }

    // The registered CSV provider with no folder, as in production, next to enabled providers.
    [Fact]
    public async Task UnsetCsvFolderDoesNotStopTheMissBeingStored()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
        services.AddSingleton<ICurrencyExchangeRateProvider>(
            Nbp(new AnswerHandler(HttpStatusCode.NotFound, "text/plain", "404 NotFound - Not Found - Brak danych"), enabled: true));
        services.AddCurrenciesApplication();
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.EnsureCreatedAsync(ct);
        var day = new DateTime(2025, 6, 17, 0, 0, 0, DateTimeKind.Utc);

        await scope.ServiceProvider.GetRequiredService<ICurrencyExchangeRateSource>()
            .ResolveAsync(DefaultCurrency.USD, DefaultCurrency.PLN, [day], false, ct);

        Assert.Single(await db.ExchangeRateMisses.ToListAsync(ct));
    }

    private static NbpCurrencyExchangeRateProvider Nbp(HttpMessageHandler handler, bool enabled) =>
        new(new HttpClient(handler), Options.Create(new NbpOptions { Enabled = enabled }), NullLogger<NbpCurrencyExchangeRateProvider>.Instance);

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
    public void DaysConfirmedTogetherExpireInNinetyDayBlocksBetweenTwoAndFourWeeks()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var misses = Enumerable.Range(0, 3650)
            .Select(i => new ExchangeRateMiss("EUR", "PLN", now.AddDays(-4000 + i), now)).ToList();

        Assert.All(misses, miss => Assert.True(miss.IsValidAt(now.AddDays(14).AddTicks(-1))));
        Assert.All(misses, miss => Assert.False(miss.IsValidAt(now.AddDays(28))));
        var blocks = misses.GroupBy(miss => DateOnly.FromDateTime(miss.Date).DayNumber / 90).ToList();
        var expiry = blocks.Select(block => Assert.Single(block.Select(miss =>
            Enumerable.Range(14, 15).First(age => !miss.IsValidAt(now.AddDays(age)))).Distinct())).ToList();
        Assert.Equal(15, expiry.Distinct().Count());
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
        provider.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(day, new CurrencyExchangeRateProviderResult(status, found ? 4m : null))]);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync(ct);
        db.ExchangeRateMisses.Add(new ExchangeRateMiss("USD", "PLN", day, DateTime.UtcNow.AddDays(-28)));
        await db.SaveChangesAsync(ct);

        for (var restart = 0; restart < 2; restart++)
        {
            var result = await ReadRateAsync(connection, provider.Object, day, ct);
            if (found) Assert.Equal(new CurrencyExchangeRateResult.Success(4m), result);
            else Assert.IsType<CurrencyExchangeRateResult.NotFound>(result);
        }
        provider.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, It.IsAny<CancellationToken>()), Times.Once);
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
        provider.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(day, new CurrencyExchangeRateProviderResult(status))]);

        await ReadRateAsync(connection, provider.Object, day, ct);
        await ReadRateAsync(connection, provider.Object, day, ct);
        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await ReadRateAsync(connection, provider.Object, day, ct, addRate: true));
        provider.Verify(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, It.IsAny<CancellationToken>()), Times.Exactly(expectedCalls));
    }

    [Theory]
    [InlineData("nbp", HttpStatusCode.OK, "application/json", "{}")]
    [InlineData("ecb", HttpStatusCode.OK, "text/html", "<html>\n<body>Maintenance</body>\n</html>")]
    [InlineData("fawaz", HttpStatusCode.NotFound, "text/html", "<html>Not found</html>")]
    public async Task InvalidAnswerStoresNoMissAndTheDayIsAskedAgain(string adapter, HttpStatusCode status, string mediaType, string body)
    {
        var ct = TestContext.Current.CancellationToken;
        // A working day, old enough to be persisted and new enough for every adapter.
        var day = new DateTime(2025, 6, 17, 0, 0, 0, DateTimeKind.Utc);
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var handler = new AnswerHandler(status, mediaType, body);
        ICurrencyExchangeRateProvider provider = adapter switch
        {
            "nbp" => new NbpCurrencyExchangeRateProvider(new HttpClient(handler), Options.Create(new NbpOptions()), NullLogger<NbpCurrencyExchangeRateProvider>.Instance),
            "ecb" => new EcbCurrencyExchangeRateProvider(new HttpClient(handler), Options.Create(new EcbOptions()), NullLogger<EcbCurrencyExchangeRateProvider>.Instance),
            _ => new FawazAhmedCurrencyApiClient(new HttpClient(handler), NullLogger<FawazAhmedCurrencyApiClient>.Instance, Mock.Of<IDateTimeProvider>())
        };
        var from = adapter == "ecb" ? new Currency(2, "EUR", "€") : DefaultCurrency.USD;
        var to = adapter == "ecb" ? DefaultCurrency.USD : DefaultCurrency.PLN;

        for (var restart = 0; restart < 2; restart++)
            Assert.IsType<CurrencyExchangeRateResult.Failed>(await ReadRateAsync(connection, provider, day, ct, from: from, to: to));

        Assert.Equal(2, handler.CallCount);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        Assert.Empty(await db.ExchangeRateMisses.ToListAsync(ct));
    }

    private sealed class AnswerHandler(HttpStatusCode status, string mediaType, string body) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) });
        }
    }

    private static async Task<CurrencyExchangeRateResult> ReadRateAsync(SqliteConnection connection, ICurrencyExchangeRateProvider provider, DateTime day, CancellationToken ct, bool addRate = false, Currency? from = null, Currency? to = null)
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
            .ResolveAsync(from ?? DefaultCurrency.USD, to ?? DefaultCurrency.PLN, [day], false, ct);
        return results[day].Result;
    }
}