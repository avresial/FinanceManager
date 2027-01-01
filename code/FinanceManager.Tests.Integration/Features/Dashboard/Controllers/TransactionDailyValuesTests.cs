using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

[Trait("Category", "Integration")]
public class TransactionDailyValuesTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 7, _other = 8;
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private TestDatabase _testDatabase = null!;
    private DateTime _today;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _today = DateTime.UtcNow.Date;
        _testDatabase = new TestDatabase();
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.AddSingleton(_testDatabase.Context);

        // Dollars cost 4 zloty and the day's number in the month in grosze. Nothing is published for euros.
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync((Currency from, Currency to, DateTime start, DateTime end) => Rates(from, to, start, end));
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency from, Currency to, DateTime start, DateTime end, CancellationToken _) => Rates(from, to, start, end));
        services.RemoveAll<ICurrencyExchangeService>();
        services.AddSingleton(_exchange.Object);

        var inflation = new Mock<IInflationIndexProvider>();
        inflation.Setup(p => p.GetIndexSeriesAsync(It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime start, DateTime end, CancellationToken _) => Enumerable.Range(0, (end.Date - start.Date).Days + 1)
                .ToDictionary(day => start.Date.AddDays(day), _ => 100m));
        services.RemoveAll<IInflationIndexProvider>();
        services.AddSingleton(inflation.Object);
    }

    [Theory]
    [InlineData(_other, "start=2026-01-01&end=2026-02-01", HttpStatusCode.Forbidden)]
    [InlineData(_owner, "start=2026-02-01&end=2026-01-01", HttpStatusCode.BadRequest)]
    [InlineData(_owner, "start=2026-01-01", HttpStatusCode.BadRequest)]
    [InlineData(_owner, "start=0001-01-01&end=2026-01-01", HttpStatusCode.BadRequest)]
    [InlineData(_owner, "start=2026-01-01&end=2026-02-01&kinds=9", HttpStatusCode.BadRequest)]
    [InlineData(_owner, "start=2026-01-01&end=2026-02-01&currencies=DOLLAR", HttpStatusCode.BadRequest)]
    [InlineData(_owner, "start=2026-01-01&end=2026-02-01", HttpStatusCode.OK)]
    public async Task DailyValues_ValidatesTheOwnerAndFilters(int userId, string query, HttpStatusCode expected)
    {
        Authorize("owner", _owner, UserRole.User);

        var response = await Client.GetAsync($"api/TransactionLog/DailyValues/{userId}?{query}", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task DailyValues_RequiresASignedInUser()
    {
        var response = await Client.GetAsync($"api/TransactionLog/DailyValues/{_owner}?start=2026-01-01&end=2026-02-01", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AllTypesInSeveralCurrencies_MatchDashboardNetWorthOnEveryDay()
    {
        AddCash(_owner, DefaultCurrency.PLN, 20, 1000m);
        AddCash(_owner, DefaultCurrency.PLN, 4, -150.55m);
        AddCash(_owner, DefaultCurrency.USD, 12, -33.33m);
        AddCash(_other, DefaultCurrency.PLN, 20, 77_777m);
        AddBond(8, DefaultCurrency.PLN, 15, 600m);
        AddInvestment(700, "USD", 5, quoted: true);
        AddInvestment(701, "USD", 9, quoted: false);
        await SaveAsync();

        var result = await ReadAsync([]);

        Assert.Equal("PLN", result.Currency);
        Assert.Equal(["USD"], result.ConvertedCurrencies);
        Assert.Equal([TransactionKindDto.Cash, TransactionKindDto.Bond, TransactionKindDto.Investment], result.Kinds);
        Assert.Empty(result.MissingCurrencies);
        Assert.Empty(result.MissingHoldings);
        Assert.Equal(849.45m, result.Points[^1].Cash);
        Assert.Equal(Math.Round(-33.33m * Rate(_today), 2), result.Points[^1].CashOwed);

        var end = Uri.EscapeDataString(UtcDay.EndOf(_today).ToString("O"));
        var netWorth = await Client.GetFromJsonAsync<List<TimeSeriesModel>>(
            $"api/MoneyFlow/GetNetWorthSeries/{_owner}/{DefaultCurrency.PLN.Id}/{_today.AddDays(-30):yyyy-MM-dd}/{end}", TestContext.Current.CancellationToken);
        Assert.Equal(31, result.Points.Count);
        Assert.All(result.Points, point =>
        {
            Assert.Equal(point.Cash + point.CashOwed + point.Bonds + point.Investments, point.Total);
            // Net worth rounds the sum, the page rounds each part.
            Assert.InRange(point.Total!.Value - netWorth!.Single(day => day.DateTime.Date == point.Date.Date).Value, -0.02m, 0.02m);
        });
    }

    [Theory]
    [InlineData(TransactionKind.Bond)]
    [InlineData(TransactionKind.Investment)]
    public async Task OneType_MatchesItsOwnValueChart(TransactionKind kind)
    {
        AddCash(_owner, DefaultCurrency.PLN, 20, 1000m);
        AddBond(8, DefaultCurrency.PLN, 15, 600m);
        AddInvestment(700, "USD", 5, quoted: true);
        await SaveAsync();

        var result = await ReadAsync([kind]);
        var hero = Assert.Single((await HttpClient.GetHoldingsValue(_owner, kind, _today.AddDays(-30), UtcDay.EndOf(_today), [])).Series);

        Assert.Equal(hero.Currency, result.Currency);
        Assert.Empty(result.ConvertedCurrencies);
        Assert.All(hero.Points, expected =>
        {
            var point = result.Points.Single(point => point.Date.Date == expected.Date.Date);
            Assert.Equal((Math.Round(expected.Value!.Value, 2), expected.Capital, expected.Benchmark), (point.Total!.Value, point.Capital, point.Benchmark));
        });
    }

    [Fact]
    public async Task SeveralTypes_LeaveOutTheTypeThatWasNotSelected()
    {
        AddCash(_owner, DefaultCurrency.USD, 20, 100m);
        AddBond(8, DefaultCurrency.PLN, 15, 600m);
        AddInvestment(700, "USD", 5, quoted: true);
        await SaveAsync();

        var result = await ReadAsync([TransactionKind.Cash, TransactionKind.Investment]);

        Assert.Equal("USD", result.Currency);
        Assert.Equal([TransactionKindDto.Cash, TransactionKindDto.Investment], result.Kinds);
        Assert.Equal((100m, 0m, 600m, 700m), (result.Points[^1].Cash, result.Points[^1].Bonds, result.Points[^1].Investments, result.Points[^1].Total));
    }

    [Fact]
    public async Task MissingRateAndMissingPrice_AreNamedAndLeftOut_WhilePurchaseCostIsUsed()
    {
        AddCash(_owner, DefaultCurrency.PLN, 20, 1000m);
        AddCash(_owner, new Currency(50, "EUR", "€"), 20, 10m);
        AddInvestment(700, "PLN", 5, quoted: false);
        AddInvestment(701, "PLN", 3, quoted: false, unitPrice: 0m);
        await SaveAsync();

        var result = await ReadAsync([]);

        Assert.Equal(["EUR"], result.MissingCurrencies);
        Assert.Equal([new TransactionMissingHoldingDto(TransactionKindDto.Investment, "T701")], result.MissingHoldings);
        Assert.Equal((1450m, true), (result.Points[^1].Total, result.Points[^1].IsPartial));
    }

    private TransactionLogHttpClient HttpClient => new(Client);

    private Task<TransactionDailyValuesDto> ReadAsync(TransactionKind[] kinds)
    {
        Authorize("owner", _owner, UserRole.User);
        return HttpClient.GetDailyValues(_owner, kinds, _today.AddDays(-30), UtcDay.EndOf(_today), [], TestContext.Current.CancellationToken);
    }

    private static decimal Rate(DateTime day) => 4m + day.Day / 100m;

    private static List<(DateTime Date, decimal? Value)> Rates(Currency from, Currency to, DateTime start, DateTime end) =>
        from.ShortName != "USD" || to.ShortName != "PLN"
            ? []
            : [.. Enumerable.Range(0, (end.Date - start.Date).Days + 1).Select(day => start.Date.AddDays(day)).Select(day => (day, (decimal?)Rate(day)))];

    private Task SaveAsync() => _testDatabase.Context.SaveChangesAsync(TestContext.Current.CancellationToken);

    private Currency Tracked(Currency currency) =>
        _testDatabase.Context.Currencies.Find(currency.Id) ?? _testDatabase.Context.Currencies.Add(currency).Entity;

    private void AddCash(int userId, Currency currency, int daysAgo, decimal amount)
    {
        currency = Tracked(currency);
        _testDatabase.Context.CurrencyEntries.Add(new CashEntry(0, _today.AddDays(-daysAgo).AddHours(9), amount) { UserId = userId, CurrencyId = currency.Id });
    }

    private void AddBond(int id, Currency currency, int daysAgo, decimal units)
    {
        var until = DateOnly.FromDateTime(_today.AddYears(5));
        _testDatabase.Context.Bonds.Add(new BondDetails($"Bond {id}", "Issuer", DateOnly.FromDateTime(_today.AddYears(-1)), until,
            [new BondCalculationMethod { Id = id, DateOperator = DateOperator.UntilDate, DateValue = until.ToString("yyyy-MM-dd"), Rate = 0.0365m }], unitValue: 1m)
        { Id = id, Currency = Tracked(currency) });
        _testDatabase.Context.BondEntries.Add(new BondEntry(0, _today.AddDays(-daysAgo), units, id) { UserId = _owner });
    }

    // Five units bought at 90 and quoted at 120 since before the range.
    private void AddInvestment(long listingId, string currency, int daysAgo, bool quoted, decimal unitPrice = 90m)
    {
        var context = _testDatabase.Context;
        context.Assets.Add(new Asset { Id = (int)listingId, Name = $"Asset {listingId}", Type = AssetType.ETF });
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
        if (quoted)
            context.PriceQuotes.Add(new PriceQuote
            {
                AssetListingId = listingId,
                Provider = MarketDataProvider.AlphaVantage,
                Price = 120m,
                Currency = currency,
                PriceTime = new DateTimeOffset(MarketCalendar.LastMarketDay(_today.AddDays(-60)), TimeSpan.Zero),
                QuoteType = PriceQuoteType.EndOfDay,
                FetchedAt = DateTimeOffset.UtcNow
            });
        context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = _owner,
            AssetListingId = listingId,
            Type = InvestmentTransactionType.Buy,
            Quantity = 5m,
            UnitPrice = unitPrice,
            Currency = currency,
            TradeDate = DateOnly.FromDateTime(_today.AddDays(-daysAgo))
        });
    }

    public override void Dispose()
    {
        base.Dispose();
        _testDatabase.Dispose();
        GC.SuppressFinalize(this);
    }
}