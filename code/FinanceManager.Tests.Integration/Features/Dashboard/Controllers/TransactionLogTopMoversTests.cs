using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Entities;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Cash.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

/// <summary>
/// The Top movers behind the Transactions page's insights: the largest inflows and outflows of the whole range for the feed's filters,
/// ranked in the settings currency (PLN by default) at one rate per currency, and only ever the signed-in owner's.
/// </summary>
[Trait("Category", "Integration")]
public class TransactionLogTopMoversTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 654;
    private static readonly DateTime _day = new(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private TestDatabase? _database;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor is not null)
            services.Remove(descriptor);
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);

        // 1 USD = 4 PLN; EUR has no rate in the look-back window, so EUR entries are left out of the ranking.
        _exchange.Setup(e => e.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"), It.Is<Currency>(c => c.ShortName == "PLN"),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime _, DateTime end, CancellationToken _) => [(end.Date.AddDays(-1), 4m), (end.Date, null)]);
        _exchange.Setup(e => e.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "EUR"), It.IsAny<Currency>(),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        services.RemoveAll<ICurrencyExchangeService>();
        services.AddSingleton(_exchange.Object);
    }

    [Fact]
    public async Task RanksTheWholeRangeAcrossKindsAndCurrencies_InPln_ShowingNativeAmounts()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var movers = await TopMovers().GetTopMovers(_owner, new TransactionLogQuery(_day, _day.AddDays(2), PageSize: 25), ct);

        Assert.NotNull(movers);
        Assert.Equal("PLN", movers.Currency);
        // 3 bond units at 100 PLN = 300, 50 USD = 200, 100 PLN, then the USD dividends (40.49 and 8.89 PLN).
        Assert.Equal([
            new(TransactionKindDto.Bond, 1, _day, "Bond name", "core", 3m, null),
            new(TransactionKindDto.Cash, 60, _day.AddHours(3), "Transfer", "Travel", 50m, "USD"),
            new(TransactionKindDto.Cash, 2, _day.AddHours(1), "Salary", " Core ", 100m, "PLN"),
            new(TransactionKindDto.Dividend, Payment(_day, "USD").Id, _day, "iShares Core S&P 500", null, 10.123456m, "USD"),
            new(TransactionKindDto.Dividend, Payment(_day.AddDays(2), "USD").Id, _day.AddDays(2), "iShares Core S&P 500", null, 2.222222m, "USD"),
        ], movers.Inflows);
        // -1 bond unit = -100 PLN, the -21 USD buy = -84 PLN, then the newest of the 40 one-zloty coffees.
        Assert.Equal([
            new(TransactionKindDto.Bond, 2, _day.AddHours(3), "Bond name", null, -1m, null),
            new(TransactionKindDto.Investment, 1, _day.AddDays(1), "CSPX", "Buy", -21m, "USD"),
            new(TransactionKindDto.Cash, 49, _day.AddHours(2).AddMinutes(39), "Coffee", null, -1m, "PLN"),
            new(TransactionKindDto.Cash, 48, _day.AddHours(2).AddMinutes(38), "Coffee", null, -1m, "PLN"),
            new(TransactionKindDto.Cash, 47, _day.AddHours(2).AddMinutes(37), "Coffee", null, -1m, "PLN"),
        ], movers.Outflows);
        Assert.Equal(["EUR"], movers.UnrankedCurrencies);
    }

    [Fact]
    public async Task FollowsTheKindCurrencySearchAndDirectionFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var client = TopMovers();

        var usdOnly = await client.GetTopMovers(_owner, new(_day, _day.AddDays(2), Currencies: ["USD"], Direction: TransactionFlow.Out), ct);
        Assert.Empty(usdOnly!.Inflows);
        Assert.Equal([1L], usdOnly.Outflows.Select(m => m.EntryId));

        var salary = await client.GetTopMovers(_owner, new(_day, _day.AddDays(2), Kinds: [TransactionKind.Cash], Search: "salary"), ct);
        Assert.Equal([2L], salary!.Inflows.Select(m => m.EntryId));
        Assert.Empty(salary.Outflows);

        var euroDividends = await client.GetTopMovers(_owner, new(_day, _day.AddDays(2), Kinds: [TransactionKind.Dividend], Currencies: ["EUR"]), ct);
        Assert.Empty(euroDividends!.Inflows);
        Assert.Equal(["EUR"], euroDividends.UnrankedCurrencies);

        var later = await client.GetTopMovers(_owner, new(_day.AddDays(10), _day.AddDays(20)), ct);
        Assert.Empty(later!.Inflows);
        Assert.Empty(later.Outflows);
        Assert.Empty(later.UnrankedCurrencies);
    }

    [Fact]
    public async Task ExcludesAndCountsUnpricedTrades()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        _database!.Context.InvestmentTransactions.AddRange(
            Trade(3, InvestmentTransactionType.Buy, quantity: 10, unitPrice: 0, fee: 2),
            Trade(4, InvestmentTransactionType.Sell, quantity: 10, unitPrice: 0, fee: 2));
        await _database.Context.SaveChangesAsync(ct);

        var trades = await TopMovers().GetTopMovers(_owner, new(_day, _day.AddDays(2), Kinds: [TransactionKind.Investment]), ct);

        Assert.Empty(trades!.Inflows);
        Assert.Equal([1L], trades.Outflows.Select(m => m.EntryId));
        Assert.Equal(2, trades.UnpricedTrades);
    }

    [Fact]
    public async Task InFilterOmitsSalesWithNegativeCashImpactFromOutflows()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        _database!.Context.InvestmentTransactions.AddRange(
            Trade(3, InvestmentTransactionType.Sell, quantity: 10, unitPrice: 0, fee: 2),
            Trade(4, InvestmentTransactionType.Sell, quantity: 1, unitPrice: 1, fee: 3),
            Trade(5, InvestmentTransactionType.Sell, quantity: 10, unitPrice: 5, fee: 2));
        await _database.Context.SaveChangesAsync(ct);

        var sales = await TopMovers().GetTopMovers(_owner,
            new(_day, _day.AddDays(2), Kinds: [TransactionKind.Investment], Direction: TransactionFlow.In), ct);

        Assert.Equal([5L], sales!.Inflows.Select(m => m.EntryId));
        Assert.Empty(sales.Outflows);
        Assert.Equal(1, sales.UnpricedTrades);
    }

    [Fact]
    public async Task ForbidsAnotherOwner_AndRejectsInvalidQueries()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var forbidden = await Assert.ThrowsAsync<HttpRequestException>(() => TopMovers().GetTopMovers(999, new(_day, _day.AddDays(2)), ct));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var reversed = await Assert.ThrowsAsync<HttpRequestException>(() => TopMovers().GetTopMovers(_owner, new(_day.AddDays(2), _day), ct));
        Assert.Equal(HttpStatusCode.BadRequest, reversed.StatusCode);
        var tooManyLabels = await Assert.ThrowsAsync<HttpRequestException>(() => TopMovers().GetTopMovers(_owner,
            new(_day, _day.AddDays(2), Labels: [.. Enumerable.Range(0, TransactionLogQuery.MaxLabels + 1).Select(i => $"label {i}")]), ct));
        Assert.Equal(HttpStatusCode.BadRequest, tooManyLabels.StatusCode);
        using var missingDates = await Client.GetAsync($"api/TransactionLog/TopMovers/{_owner}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingDates.StatusCode);
    }

    private TransactionLogHttpClient TopMovers() => new(Client);

    private DividendPayment Payment(DateTime date, string currency) =>
        _database!.Context.DividendPayments.AsNoTracking().Single(p => p.UserId == _owner && p.PaymentDate == DateOnly.FromDateTime(date) && p.Currency == currency);

    // Another owner's rows share every currency, bond and listing, and are each the largest of their kind, so a leak would top the lists.
    private async Task SeedAsync(CancellationToken ct)
    {
        var db = _database!.Context;
        db.Currencies.Add(DefaultCurrency.USD);
        db.CurrencyEntries.Add(new CashEntry(1, _day.AddDays(-1), 1000) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Before the range" });
        db.CurrencyEntries.Add(new CashEntry(2, _day.AddHours(1), 100) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Salary", Labels = [new FinancialLabel { Name = " Core " }] });
        for (var i = 0; i < 40; i++)
            db.CurrencyEntries.Add(new CashEntry(10 + i, _day.AddHours(2).AddMinutes(i), -1) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Coffee" });
        db.CurrencyEntries.Add(new CashEntry(60, _day.AddHours(3), 50) { UserId = _owner, CurrencyId = DefaultCurrency.USD.Id, Description = "Transfer", Labels = [new FinancialLabel { Name = "Travel" }] });
        db.CurrencyEntries.Add(new CashEntry(99, _day.AddHours(1), 5000) { UserId = 999, CurrencyId = DefaultCurrency.PLN.Id, Description = "Salary" });
        db.CurrencyEntries.Add(new CashEntry(98, _day.AddHours(1), -5000) { UserId = 999, CurrencyId = DefaultCurrency.PLN.Id, Description = "Rent" });
        db.Set<BondDetails>().Add(new BondDetails("Bond name", "Issuer", DateOnly.FromDateTime(_day), DateOnly.FromDateTime(_day.AddYears(1)), []) { Id = 7 });
        db.BondEntries.AddRange(
            new BondEntry(1, _day, 3, 7) { UserId = _owner, Labels = [new FinancialLabel { Name = "core" }] },
            new BondEntry(2, _day.AddHours(3), -1, 7) { UserId = _owner },
            new BondEntry(98, _day.AddHours(1), 500, 7) { UserId = 999 });
        db.AssetListings.Add(new AssetListing
        {
            Id = 31,
            Ticker = "CSPX",
            Asset = new Asset { Id = 31, Name = "iShares Core S&P 500" },
            ExchangeMic = "XLON",
            ExchangeName = "London",
            TradingCurrency = "USD"
        });
        db.InvestmentTransactions.AddRange(
            new InvestmentTransaction
            {
                EntryId = 1,
                UserId = _owner,
                AssetListingId = 31,
                TradeDate = DateOnly.FromDateTime(_day.AddDays(1)),
                Type = InvestmentTransactionType.Buy,
                Quantity = 2,
                UnitPrice = 10,
                Fee = 1,
                Currency = "USD"
            },
            new InvestmentTransaction
            {
                EntryId = 2,
                UserId = 999,
                AssetListingId = 31,
                TradeDate = DateOnly.FromDateTime(_day),
                Type = InvestmentTransactionType.Buy,
                Quantity = 500,
                UnitPrice = 10,
                Currency = "USD"
            });
        db.DividendPayments.AddRange(
            NewPayment(_owner, _day, "USD", 10.123456m),
            NewPayment(_owner, _day.AddDays(2), "USD", 2.222222m),
            NewPayment(_owner, _day.AddDays(1), "EUR", 3.125m),
            NewPayment(_owner, _day.AddDays(-1), "USD", 100m),
            NewPayment(999, _day, "USD", 500m));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        Authorize("owner", _owner, UserRole.User);
    }

    private static InvestmentTransaction Trade(long id, InvestmentTransactionType type, decimal quantity, decimal unitPrice, decimal fee) => new()
    {
        EntryId = id,
        UserId = _owner,
        AssetListingId = 31,
        TradeDate = DateOnly.FromDateTime(_day.AddDays(1)),
        Type = type,
        Quantity = quantity,
        UnitPrice = unitPrice,
        Fee = fee,
        Currency = "USD"
    };

    private static DividendPayment NewPayment(int owner, DateTime date, string currency, decimal amount) => new()
    {
        UserId = owner,
        AssetListingId = 31,
        PaymentDate = DateOnly.FromDateTime(date),
        Currency = currency,
        Amount = amount,
        Notes = "Quarterly"
    };
}