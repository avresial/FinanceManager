using FinanceManager.Application.Dashboard;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

[Trait("Category", "Integration")]
public class TransactionHoldingsValueTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private TestDatabase _testDatabase = null!;
    private DateTime _nowUtc;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _nowUtc = DateTime.UtcNow;
        _testDatabase = new TestDatabase();
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor != null)
            services.Remove(descriptor);

        services.AddSingleton(_testDatabase.Context);
        // A flat index keeps the default benchmark offline: it then tracks the contributions exactly.
        var inflation = new Mock<IInflationIndexProvider>();
        inflation.Setup(p => p.GetIndexSeriesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime start, DateTime end, CancellationToken _) => Enumerable.Range(0, (end.Date - start.Date).Days + 1)
                .ToDictionary(day => start.Date.AddDays(day), _ => 100m));
        services.RemoveAll<IInflationIndexProvider>();
        services.AddSingleton(inflation.Object);
    }

    [Theory]
    [InlineData(5, "", HttpStatusCode.BadRequest)]
    [InlineData(5, "&kinds=Cash", HttpStatusCode.BadRequest)]
    [InlineData(5, "&kinds=Bond&kinds=Investment", HttpStatusCode.BadRequest)]
    [InlineData(6, "&kinds=Bond", HttpStatusCode.Forbidden)]
    [InlineData(5, "&kinds=Bond", HttpStatusCode.OK)]
    public async Task HoldingsValue_RequiresTheOwnerAndExactlyOneAssetKind(int userId, string kinds, HttpStatusCode expected)
    {
        Authorize("owner", 5, UserRole.User);

        var response = await Client.GetAsync($"api/TransactionLog/HoldingsValueByCurrency/{userId}?start=2026-01-01&end=2026-02-01{kinds}",
            TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Bonds_InOneCurrency_ChartValueAndCapitalThatEndOnTheHeadline()
    {
        var ct = TestContext.Current.CancellationToken;
        _testDatabase.Context.Bonds.Add(CreateBondDetails(8));
        await _testDatabase.Context.SaveChangesAsync(ct);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, _nowUtc.AddDays(-20), 6000m, 8) { UserId = -8 },
            new BondEntry(2, _nowUtc.AddDays(-10), 6000m, 8) { UserId = -8 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("guest", -8, UserRole.User);

        var result = await ReadAsync(-8, TransactionKind.Bond, []);

        var group = Assert.Single(result.Groups);
        Assert.Equal("PLN", group.Currency);
        Assert.Null(result.BenchmarkName);
        Assert.Equal(_nowUtc.Date, Points(result, "PLN")[^1].Date.Date);
        Assert.Equal(group.CapitalValue, Points(result, "PLN")[^1].Capital);
        Assert.Equal(group.CurrentValue, Points(result, "PLN")[^1].Value);
        // Leading days before the first purchase are trimmed.
        Assert.Equal(_nowUtc.AddDays(-20).Date, Points(result, "PLN")[0].Date.Date);
        Assert.All(Points(result, "PLN"), point => Assert.Null(point.Benchmark));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public async Task Bonds_ShowHealthySubtotalAndChartGapBeforeAnyPriceIsAvailable(string? dateValue)
    {
        var ct = TestContext.Current.CancellationToken;
        var healthy = CreateBondDetails(8);
        var missing = CreateBondDetails(9);
        missing.Name = "Unavailable bond";
        missing.CalculationMethods = dateValue is null
            ? []
            : [new() { DateOperator = DateOperator.UntilDate, DateValue = dateValue, Rate = 0.05m }];
        missing.Currency = healthy.Currency;
        _testDatabase.Context.Bonds.AddRange(healthy, missing);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, _nowUtc.AddDays(-20), 8m, missing.Id) { UserId = -8 },
            new BondEntry(2, _nowUtc.AddDays(-10), 6m, healthy.Id) { UserId = -8 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("guest", -8, UserRole.User);

        var result = await ReadAsync(-8, TransactionKind.Bond, []);

        var group = Assert.Single(result.Groups);
        Assert.Equal(1, group.ValuedPositions);
        Assert.Equal(1, group.UnavailablePositions);
        Assert.Equal(missing.Name, group.MissingBondNames);
        var series = Assert.Single(result.Series);
        Assert.Equal(missing.Name, series.MissingBondNames);
        Assert.Null(series.Points[0].Value);
        Assert.Null(series.Points[0].Capital);
        Assert.Equal(group.CapitalValue, series.Points[^1].Capital);
        Assert.Equal(group.CurrentValue, series.Points[^1].Value);
    }

    [Fact]
    public async Task Bonds_InSeveralCurrencies_ChartEachWithoutConverting()
    {
        var ct = TestContext.Current.CancellationToken;
        var usd = CreateBondDetails(9);
        usd.Currency = DefaultCurrency.USD;
        _testDatabase.Context.Bonds.AddRange(CreateBondDetails(8), usd);
        await _testDatabase.Context.SaveChangesAsync(ct);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, _nowUtc.AddDays(-1), 6000m, 8) { UserId = -8 },
            new BondEntry(2, _nowUtc.AddDays(-1), 100m, 9) { UserId = -8 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("guest", -8, UserRole.User);

        var all = await ReadAsync(-8, TransactionKind.Bond, []);
        var pln = await ReadAsync(-8, TransactionKind.Bond, ["PLN"]);

        Assert.Equal(["PLN", "USD"], all.Groups.Select(g => g.Currency));
        Assert.Equal(["PLN", "USD"], all.Series.Select(s => s.Currency));
        Assert.All(all.Groups, group =>
        {
            var last = Points(all, group.Currency!)[^1];
            Assert.Equal(group.CapitalValue, last.Capital);
            Assert.Equal(group.CurrentValue, last.Value);
        });
        Assert.Equal("PLN", Assert.Single(pln.Groups).Currency);
        Assert.Equal(Points(all, "PLN"), Points(pln, "PLN"));
        Assert.Single(pln.Series);
    }

    [Fact]
    public async Task Investments_InOneCurrency_ChartValueBenchmarkAndCapital()
    {
        await SeedInvestmentAsync(userId: 7);
        Authorize("owner", 7, UserRole.User);

        var result = await ReadAsync(7, TransactionKind.Investment, []);

        Assert.Equal(new AssetAppreciationGroupDto("USD", 450m, 600m, 1, 0, 0), Assert.Single(result.Groups));
        Assert.Equal(TransactionHoldingsValueService.DefaultBenchmarkName, result.BenchmarkName);
        Assert.NotEmpty(Points(result, "USD"));
        Assert.Equal(_nowUtc.Date, Points(result, "USD")[^1].Date.Date);
        Assert.Equal(450m, Points(result, "USD")[^1].Capital);
        // The benchmark receives the purchase cost, not the market value of 600, and the flat index keeps it there.
        Assert.Equal(450m, Points(result, "USD")[^1].Benchmark);
        Assert.Equal(_nowUtc.AddDays(-5).Date, Points(result, "USD")[0].Date.Date);
    }

    [Fact]
    public async Task Bonds_ACurrencySoldOutInsideTheRange_KeepsItsOwnChart()
    {
        var ct = TestContext.Current.CancellationToken;
        var usd = CreateBondDetails(9);
        usd.Currency = DefaultCurrency.USD;
        _testDatabase.Context.Bonds.AddRange(CreateBondDetails(8), usd);
        await _testDatabase.Context.SaveChangesAsync(ct);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, _nowUtc.AddDays(-20), 1000m, 8) { UserId = -8 },
            new BondEntry(2, _nowUtc.AddDays(-15), 500m, 9) { UserId = -8 },
            new BondEntry(3, _nowUtc.AddDays(-5), -500m, 9) { UserId = -8 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("guest", -8, UserRole.User);

        var result = await ReadAsync(-8, TransactionKind.Bond, []);

        Assert.Equal(["PLN", "USD"], result.Groups.Select(g => g.Currency));
        Assert.Equal(1000m, Points(result, "PLN")[^1].Capital);
        Assert.Equal(500m, Points(result, "USD")[0].Capital);
        Assert.Equal((0m, 0m), (Points(result, "USD")[^1].Value, Points(result, "USD")[^1].Capital));
    }

    [Fact]
    public async Task Investments_ACurrencySoldOutInsideTheRange_KeepsItsOwnChart()
    {
        await SeedInvestmentAsync(userId: 7);
        await SeedInvestmentAsync(userId: 7, listingId: 701, currency: "EUR", boughtDaysAgo: 15, soldDaysAgo: 8);
        Authorize("owner", 7, UserRole.User);

        var result = await ReadAsync(7, TransactionKind.Investment, []);

        Assert.Equal(["EUR", "USD"], result.Groups.Select(g => g.Currency));
        Assert.Equal((600m, 450m), (Points(result, "USD")[^1].Value, Points(result, "USD")[^1].Capital));
        Assert.Equal(450m, Points(result, "EUR")[0].Capital);
        Assert.Equal((0m, 0m), (Points(result, "EUR")[^1].Value, Points(result, "EUR")[^1].Capital));
    }

    [Fact]
    public async Task Investments_InSeveralCurrencies_ChartEachUpToItsHeadline()
    {
        await SeedInvestmentAsync(userId: 7);
        await SeedInvestmentAsync(userId: 7, listingId: 701, currency: "EUR", boughtDaysAgo: 15);
        Authorize("owner", 7, UserRole.User);

        var result = await ReadAsync(7, TransactionKind.Investment, []);

        Assert.Equal(["EUR", "USD"], result.Series.Select(s => s.Currency));
        Assert.All(result.Groups, group =>
        {
            var last = Points(result, group.Currency!)[^1];
            Assert.Equal(group.CapitalValue, last.Capital);
            Assert.Equal(group.CurrentValue, last.Value);
            Assert.Equal(last.Capital, last.Benchmark);
        });
        Assert.Equal(_nowUtc.AddDays(-15).Date, Points(result, "EUR")[0].Date.Date);
    }

    [Fact]
    public async Task Bonds_OverTwoYears_ChartDailyPointsDatedOnTheDayTheyHappened()
    {
        var ct = TestContext.Current.CancellationToken;
        _testDatabase.Context.Bonds.Add(CreateBondDetails(8, issuedYearsAgo: 3));
        await _testDatabase.Context.SaveChangesAsync(ct);
        var firstBuy = _nowUtc.AddDays(-500);
        var secondBuy = _nowUtc.AddDays(-10);
        _testDatabase.Context.BondEntries.AddRange(
            new BondEntry(1, firstBuy, 6000m, 8) { UserId = -8 },
            new BondEntry(2, secondBuy, 6000m, 8) { UserId = -8 });
        await _testDatabase.Context.SaveChangesAsync(ct);
        Authorize("guest", -8, UserRole.User);

        var result = await ReadAsync(-8, TransactionKind.Bond, [], _nowUtc.AddYears(-2));

        var group = Assert.Single(result.Groups);
        Assert.Equal(firstBuy.Date, Points(result, "PLN")[0].Date.Date);
        Assert.Equal((_nowUtc.Date - firstBuy.Date).Days + 1, Points(result, "PLN").Count);
        var byDay = Points(result, "PLN").ToDictionary(point => point.Date.Date);
        Assert.Equal(6000m, byDay[secondBuy.Date.AddDays(-1)].Capital);
        Assert.Equal(12000m, byDay[secondBuy.Date].Capital);
        Assert.True(byDay[secondBuy.Date].Value > byDay[secondBuy.Date.AddDays(-1)].Value + 5000m);
        Assert.Equal(_nowUtc.Date, Points(result, "PLN")[^1].Date.Date);
        Assert.Equal(group.CurrentValue, Points(result, "PLN")[^1].Value);
    }

    private static List<HoldingsValuePointDto> Points(TransactionHoldingsValueDto value, string currency) =>
        Assert.Single(value.Series, series => series.Currency == currency).Points;

    private async Task<TransactionHoldingsValueDto> ReadAsync(int userId, TransactionKind kind, string[] currencies, DateTime? start = null) =>
        await new TransactionLogHttpClient(Client).GetHoldingsValue(userId, kind, start ?? _nowUtc.AddMonths(-1), _nowUtc, currencies);

    private static BondDetails CreateBondDetails(int id, int issuedYearsAgo = 1)
    {
        var now = DateTime.UtcNow;
        var calculationMethod = new BondCalculationMethod
        {
            Id = id,
            DateOperator = DateOperator.UntilDate,
            DateValue = DateOnly.FromDateTime(now.AddYears(1)).ToString("yyyy-MM-dd"),
            Rate = 0.0365m
        };

        return new BondDetails($"Bond {id}", "Test Issuer", DateOnly.FromDateTime(now.AddYears(-issuedYearsAgo)), DateOnly.FromDateTime(now.AddYears(5)),
            [calculationMethod], unitValue: 1m)
        { Id = id };
    }

    // Five units bought at 90 and quoted at 120, in the listing's currency; a sell day closes the position again.
    private async Task SeedInvestmentAsync(int userId, long listingId = 700, string currency = "USD", int boughtDaysAgo = 5, int? soldDaysAgo = null)
    {
        var context = _testDatabase.Context;
        var ct = TestContext.Current.CancellationToken;
        context.Assets.Add(new Asset { Id = (int)listingId, Name = $"Asset {listingId}", Type = AssetType.ETF, TotalExpenseRatio = 0.005m });
        context.AssetListings.Add(new AssetListing
        {
            Id = listingId,
            AssetId = (int)listingId,
            Ticker = $"T{listingId}",
            ExchangeMic = "XNAS",
            ExchangeName = "United States",
            TradingCurrency = currency,
            PriceMultiplier = 1m,
            IsActive = true
        });
        context.PriceQuotes.Add(new PriceQuote
        {
            AssetListingId = listingId,
            Provider = MarketDataProvider.AlphaVantage,
            Price = 120m,
            Currency = currency,
            PriceTime = new DateTimeOffset(MarketCalendar.LastMarketDay(_nowUtc), TimeSpan.Zero),
            QuoteType = PriceQuoteType.EndOfDay,
            FetchedAt = DateTimeOffset.UtcNow
        });
        context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = userId,
            AssetListingId = listingId,
            Type = InvestmentTransactionType.Buy,
            Quantity = 5m,
            UnitPrice = 90m,
            Currency = currency,
            TradeDate = DateOnly.FromDateTime(_nowUtc.AddDays(-boughtDaysAgo))
        });
        if (soldDaysAgo is int sold)
            context.InvestmentTransactions.Add(new InvestmentTransaction
            {
                UserId = userId,
                AssetListingId = listingId,
                Type = InvestmentTransactionType.Sell,
                Quantity = 5m,
                UnitPrice = 100m,
                Currency = currency,
                TradeDate = DateOnly.FromDateTime(_nowUtc.AddDays(-sold))
            });
        await context.SaveChangesAsync(ct);
    }

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase.Dispose();
        GC.SuppressFinalize(this);
    }
}