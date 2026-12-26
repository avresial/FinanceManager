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
    private static readonly DateTime _weekday = new(2025, 6, 17, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutCsvFolderMissesSurviveRestartOnlyWhenEcbIsEnabled(bool enabled)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync(ct);
        var nbp = new AnswerHandler(HttpStatusCode.NotFound, "text/plain", "404 NotFound - Not Found - Brak danych");
        var ecb = new AnswerHandler(HttpStatusCode.NotFound, "text/plain", "No Series was returned");
        var eur = new Currency(2, "EUR", "€");
        var day = new DateTime(2023, 6, 20, 0, 0, 0, DateTimeKind.Utc);
        for (var restart = 0; restart < 2; restart++)
        {
            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
            services.AddSingleton<ICurrencyExchangeRateProvider>(Nbp(nbp, new()));
            var options = new EcbOptions { Enabled = enabled };
            services.AddScoped<ICurrencyExchangeRateProvider>(_ => new EcbCurrencyExchangeRateProvider(
                new HttpClient(ecb), Options.Create(new EcbOptions { Enabled = options.Enabled }), NullLogger<EcbCurrencyExchangeRateProvider>.Instance));
            services.AddSingleton<ICurrencyExchangeRateProvider>(new FawazAhmedCurrencyApiClient(
                new HttpClient(nbp), NullLogger<FawazAhmedCurrencyApiClient>.Instance, Mock.Of<IDateTimeProvider>()));
            services.AddCurrenciesApplication();
            await using var root = services.BuildServiceProvider();

            async Task Read()
            {
                await using var scope = root.CreateAsyncScope();
                var results = await scope.ServiceProvider.GetRequiredService<ICurrencyExchangeRateSource>()
                    .ResolveAsync(eur, DefaultCurrency.PLN, [day], false, ct);
                Assert.IsType<CurrencyExchangeRateResult.NotFound>(results[day].Result);
            }

            await Read();
            await Read();
            Assert.Equal(enabled ? 1 : 0, await db.ExchangeRateMisses.CountAsync(ct));
            Assert.Equal(enabled ? 1 : restart + 1, nbp.CallCount);
            Assert.Equal(enabled ? 1 : 0, ecb.CallCount);
            if (!enabled && restart == 1)
            {
                options.Enabled = true;
                await Read();
                Assert.Equal(1, ecb.CallCount);
                Assert.Single(await db.ExchangeRateMisses.ToListAsync(ct));
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("https://user:password@example.org/api")]
    [InlineData("https://example.org/api?key=value")]
    public void UnconfiguredOrCredentialBearingAddressCannotConfirmMisses(string address)
    {
        var provider = Nbp(new AnswerHandler(HttpStatusCode.BadRequest, "text/plain", ""), new() { BaseUrl = address });
        Assert.Empty(provider.MissCacheSettings);
        Assert.True(provider.BlocksMissConfirmation(DefaultCurrency.USD, DefaultCurrency.PLN));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisabledProviderDoesNotConfirmAWeekdayAndCanAnswerAfterRestart(bool nbp)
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
            ? Nbp(handler, new() { Enabled = enabled })
            : new EcbCurrencyExchangeRateProvider(new HttpClient(handler), Options.Create(new EcbOptions { Enabled = enabled }), NullLogger<EcbCurrencyExchangeRateProvider>.Instance);
        var from = nbp ? DefaultCurrency.USD : new Currency(2, "EUR", "€");
        await ReadRateAsync(connection, Provider(false), _weekday, ct, from: from);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        Assert.Empty(await db.ExchangeRateMisses.ToListAsync(ct));
        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await ReadRateAsync(connection, Provider(true), _weekday, ct, from: from));
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task DisabledNbpDoesNotBlockWeekendsOrNonPlnPairs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var handler = new AnswerHandler(HttpStatusCode.BadRequest, "text/plain", "");
        var provider = Nbp(handler, new() { Enabled = false });
        await ReadRateAsync(connection, provider, _weekday.AddDays(4), ct);
        await ReadRateAsync(connection, provider, _weekday, ct, to: new Currency(2, "EUR", "€"));
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        Assert.Equal(2, await db.ExchangeRateMisses.CountAsync(ct));
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task CsvConfigurationAndNewFilesInvalidateMissesAcrossRequests()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync(ct);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
            var services = new ServiceCollection();
            services.AddMemoryCache();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
            services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
            services.AddCurrenciesApplication();
            await using var root = services.BuildServiceProvider();
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync(ct);

            async Task<CurrencyExchangeRateResult> Read()
            {
                await using var scope = root.CreateAsyncScope();
                var results = await scope.ServiceProvider.GetRequiredService<ICurrencyExchangeRateSource>()
                    .ResolveAsync(DefaultCurrency.USD, DefaultCurrency.PLN, [_weekday], true, ct);
                return results[_weekday].Result;
            }

            const string key = "CurrencyExchangeRates:CsvDirectory";
            foreach (var directory in new[] { Path.Combine(folder.FullName, "missing"), folder.FullName })
            {
                configuration[key] = directory;
                Assert.IsType<CurrencyExchangeRateResult.NotFound>(await Read());
                Assert.Empty(await db.ExchangeRateMisses.ToListAsync(ct));
            }
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "eurpln_d.csv"), "Date,Close\n2025-06-17,5", ct);
            Assert.IsType<CurrencyExchangeRateResult.NotFound>(await Read());
            Assert.Single(await db.ExchangeRateMisses.ToListAsync(ct));
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "usdpln_d.csv"), "Date,Close\n2025-06-17,4", ct);
            Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await Read());
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedSettingsBypassMemoryAndPersistentMissInSameProcess(bool enabled)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
        services.AddScoped<IExchangeRateRepository, ExchangeRateRepository>();
        services.AddCurrenciesApplication();
        services.RemoveAll<ICurrencyExchangeRateProvider>();
        var missing = new AnswerHandler(HttpStatusCode.NotFound, "text/plain", "404 NotFound - Not Found - Brak danych");
        var found = new AnswerHandler(HttpStatusCode.OK, "application/json", """{"rates":[{"effectiveDate":"2025-06-17","mid":4}]}""");
        var current = Nbp(missing, new() { Enabled = enabled });
        services.AddScoped<ICurrencyExchangeRateProvider>(_ => current);
        await using var root = services.BuildServiceProvider();

        async Task<CurrencyExchangeRateResult> Read()
        {
            await using var scope = root.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync(ct);
            var results = await scope.ServiceProvider.GetRequiredService<ICurrencyExchangeRateSource>()
                .ResolveAsync(DefaultCurrency.USD, DefaultCurrency.PLN, [_weekday], true, ct);
            return results[_weekday].Result;
        }

        Assert.IsType<CurrencyExchangeRateResult.NotFound>(await Read());
        Assert.IsType<CurrencyExchangeRateResult.NotFound>(await Read());
        Assert.Equal(enabled ? 1 : 0, missing.CallCount);
        current = Nbp(found, enabled ? new() { BaseUrl = "https://new.example" } : new());
        Assert.Equal(new CurrencyExchangeRateResult.Success(4m), await Read());
        Assert.Equal(1, found.CallCount);
    }

    [Fact]
    public async Task LegacyRowAndDifferentAddressAreRecheckedOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(ct);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync(ct);
        db.ExchangeRateMisses.Add(new("USD", "PLN", _weekday, DateTime.UtcNow));
        await db.SaveChangesAsync(ct);
        var handler = new AnswerHandler(HttpStatusCode.NotFound, "text/plain", "404 NotFound - Not Found - Brak danych");
        foreach (var address in new[] { "https://a.example", "https://b.example" })
        {
            for (var restart = 0; restart < 2; restart++)
                Assert.IsType<CurrencyExchangeRateResult.NotFound>(await ReadRateAsync(connection, Nbp(handler, new() { BaseUrl = address }), _weekday, ct));
        }
        Assert.Equal(2, handler.CallCount);
        Assert.Single(await db.ExchangeRateMisses.ToListAsync(ct));
    }

    private static NbpCurrencyExchangeRateProvider Nbp(HttpMessageHandler handler, NbpOptions options) =>
        new(new HttpClient(handler), Options.Create(options), NullLogger<NbpCurrencyExchangeRateProvider>.Instance);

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
        await new ExchangeRateRepository(first).AddConfirmedMisses("USD", "PLN", [day, day.AddDays(1)], "current", ct);
        await repository.AddConfirmedMisses("usd", "pln", [day.AddDays(1), day.AddDays(2)], "current", ct);

        var stored = await repository.GetConfirmedMisses("USD", "PLN", day, day.AddDays(2), "current", ct);
        Assert.Equal([day, day.AddDays(1), day.AddDays(2)], stored.Order());
        Assert.Empty(await repository.GetConfirmedMisses("PLN", "USD", day, day.AddDays(2), "current", ct));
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
        provider.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, day, day, It.IsAny<CancellationToken>()))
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