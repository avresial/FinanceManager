using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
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
using System.Net;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

/// <summary>
/// The Range change behind the Transactions page's insights: the net change of the whole range for the feed's filters, however many
/// pages the feed would need, per currency and kind, and only ever the signed-in owner's.
/// </summary>
[Trait("Category", "Integration")]
public class TransactionLogRangeChangeTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 653;
    private static readonly DateTime _day = new(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
    private TestDatabase? _database;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor is not null)
            services.Remove(descriptor);
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);
    }

    [Fact]
    public async Task SumsTheWholeRange_PerKindAndCurrency_NotJustTheFirstPage()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var lines = await RangeChange().GetRangeChange(_owner, new TransactionLogQuery(_day, _day.AddDays(2), PageSize: 25), ct);

        // 40 PLN entries of -1 (more than a page) and a +100 salary; one USD entry; bond units +3 and -1; a 2 x 10 USD buy with a 1 USD fee.
        Assert.Equal([
            new(TransactionKindDto.Cash, "PLN", 60m, 41),
            new(TransactionKindDto.Cash, "USD", 50m, 1),
            new(TransactionKindDto.Bond, null, 2m, 2),
            new(TransactionKindDto.Investment, "USD", -21m, 1),
            new(TransactionKindDto.Dividend, "EUR", 3.125m, 1),
            new(TransactionKindDto.Dividend, "USD", 12.345678m, 2),
        ], lines);
    }

    [Fact]
    public async Task FollowsTheKindCurrencyAndSearchFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var client = RangeChange();

        Assert.Equal([new TransactionRangeChangeDto(TransactionKindDto.Cash, "USD", 50m, 1), new(TransactionKindDto.Investment, "USD", -21m, 1),
                new(TransactionKindDto.Dividend, "USD", 12.345678m, 2)],
            await client.GetRangeChange(_owner, new(_day, _day.AddDays(2), Currencies: ["USD"]), ct));
        Assert.Equal([new TransactionRangeChangeDto(TransactionKindDto.Cash, "PLN", 100m, 1)],
            await client.GetRangeChange(_owner, new(_day, _day.AddDays(2), Kinds: [TransactionKind.Cash], Search: "salary"), ct));
        Assert.Equal([new TransactionRangeChangeDto(TransactionKindDto.Bond, null, 2m, 2)],
            await client.GetRangeChange(_owner, new(_day, _day.AddDays(2), Kinds: [TransactionKind.Bond]), ct));
        Assert.Empty((await client.GetRangeChange(_owner, new(_day.AddDays(10), _day.AddDays(20)), ct))!);
    }

    [Theory]
    [InlineData(false, null, null, null, null)]
    [InlineData(false, null, null, TransactionFlow.In, null)]
    [InlineData(false, null, null, TransactionFlow.Out, null)]
    [InlineData(true, null, null, TransactionFlow.In, null)]
    [InlineData(true, null, null, TransactionFlow.Out, null)]
    [InlineData(true, "usd", "quarterly", null, null)]
    [InlineData(true, "eur", "s&p", null, null)]
    [InlineData(true, "pln", "quarterly", null, null)]
    [InlineData(false, null, null, null, new[] { "core" })]
    [InlineData(false, null, null, null, new[] { "core", "TRAVEL" })]
    [InlineData(false, null, null, TransactionFlow.Out, new[] { "core" })]
    [InlineData(true, null, null, null, new[] { "core" })]
    [InlineData(false, null, "travel", null, null)]
    public async Task RangeChangeMatchesTheSumOfEveryFilteredDayNet(bool dividendsOnly, string? currency, string? search,
        TransactionFlow? direction, string[]? labels)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var client = RangeChange();
        var query = new TransactionLogQuery(_day, _day.AddDays(2), PageSize: 10,
            Kinds: dividendsOnly ? [TransactionKind.Dividend] : null,
            Currencies: currency is null ? null : [currency], Search: search, Direction: direction, Labels: labels);

        List<TransactionHistoryItem> items = [];
        TransactionHistoryPage page;
        do
        {
            page = await client.GetItemsPage(_owner, query, ct);
            items.AddRange(page.Items);
            query = query with { Cursor = page.NextCursor };
        } while (page.NextCursor is not null);

        var dayNets = items.GroupBy(item => item.Date.Date).SelectMany(TransactionDayNet.Calculate);
        var range = await client.GetRangeChange(_owner, query, ct);
        Assert.NotNull(range);
        if (direction == TransactionFlow.Out || labels is { Length: > 0 })
            Assert.DoesNotContain(range, line => line.Kind == TransactionKindDto.Dividend);
        Assert.Equal(items.Count, range.Sum(line => line.Count));
        Assert.Equal(
            dayNets.GroupBy(part => part.Currency, StringComparer.OrdinalIgnoreCase)
                .Select(group => (group.Key, Net: group.Sum(part => part.Amount))).OrderBy(part => part.Key),
            range.GroupBy(line => line.Currency, StringComparer.OrdinalIgnoreCase)
                .Select(group => (group.Key, Net: group.Sum(line => line.Net))).OrderBy(part => part.Key));
    }

    [Fact]
    public async Task ReportsUnpricedTradesCount_WithoutRunningPriceRecovery()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var db = _database!.Context;
        db.InvestmentTransactions.Add(new InvestmentTransaction
        {
            EntryId = 3,
            UserId = _owner,
            AssetListingId = 31,
            TradeDate = DateOnly.FromDateTime(_day.AddDays(1)),
            Type = InvestmentTransactionType.Buy,
            Quantity = 5,
            UnitPrice = 0m,
            Fee = 2m,
            Currency = "USD"
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var lines = await RangeChange().GetRangeChange(_owner, new TransactionLogQuery(_day, _day.AddDays(2), Kinds: [TransactionKind.Investment]), ct);

        Assert.Equal([new TransactionRangeChangeDto(TransactionKindDto.Investment, "USD", -23m, 2, UnpricedCount: 1)], lines);
        var stored = await db.InvestmentTransactions.AsNoTracking().SingleAsync(t => t.EntryId == 3, ct);
        Assert.Equal(0m, stored.UnitPrice);
    }

    [Fact]
    public async Task ForbidsAnotherOwner_AndRejectsAReversedRange()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var forbidden = await Assert.ThrowsAsync<HttpRequestException>(() => RangeChange().GetRangeChange(999, new(_day, _day.AddDays(2)), ct));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var invalid = await Assert.ThrowsAsync<HttpRequestException>(() => RangeChange().GetRangeChange(_owner, new(_day.AddDays(2), _day), ct));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var missingDates = await Client.GetAsync($"api/TransactionLog/RangeChange/{_owner}", ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingDates.StatusCode);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("eur", null, null)]
    [InlineData(null, "salary", null)]
    [InlineData(null, null, TransactionFlow.Out)]
    public async Task DaysMatchTheDaysOfEveryFilteredRow(string? currency, string? search, TransactionFlow? direction)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        var client = RangeChange();
        var query = new TransactionLogQuery(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), _day.AddDays(2), PageSize: 100,
            Currencies: currency is null ? null : [currency], Search: search, Direction: direction);

        var page = await client.GetItemsPage(_owner, query, ct);

        Assert.Null(page.NextCursor);
        Assert.NotEmpty(page.Items);
        Assert.Equal(page.Items.Select(item => DateOnly.FromDateTime(item.Date)).Distinct().Order(), await client.GetDays(_owner, query, ct));
    }

    [Fact]
    public async Task Days_ForbidsAnotherOwner_AndRejectsAReversedRange()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var forbidden = await Assert.ThrowsAsync<HttpRequestException>(() => RangeChange().GetDays(999, new(_day, _day.AddDays(2)), ct));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var invalid = await Assert.ThrowsAsync<HttpRequestException>(() => RangeChange().GetDays(_owner, new(_day.AddDays(2), _day), ct));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    private TransactionLogHttpClient RangeChange() => new(Client);

    // Another owner's rows share every currency, bond and listing, so a leak would change the sums.
    private async Task SeedAsync(CancellationToken ct)
    {
        var db = _database!.Context;
        db.Currencies.Add(DefaultCurrency.USD);
        db.CurrencyEntries.Add(new CashEntry(1, _day.AddDays(-1), 1000) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Before the range" });
        db.CurrencyEntries.Add(new CashEntry(2, _day.AddHours(1), 100) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Salary", Labels = [new FinancialLabel { Name = " Core " }] });
        for (var i = 0; i < 40; i++)
            db.CurrencyEntries.Add(new CashEntry(10 + i, _day.AddHours(2).AddMinutes(i), -1) { UserId = _owner, CurrencyId = DefaultCurrency.PLN.Id, Description = "Coffee" });
        db.CurrencyEntries.Add(new CashEntry(60, _day.AddHours(3), 50) { UserId = _owner, CurrencyId = DefaultCurrency.USD.Id, Description = "Transfer", Labels = [new FinancialLabel { Name = "Travel" }] });
        db.CurrencyEntries.Add(new CashEntry(99, _day.AddHours(1), 5000) { UserId = 999, CurrencyId = DefaultCurrency.PLN.Id, Description = "Salary", Labels = [new FinancialLabel { Name = "Core" }] });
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
                Currency = "USD",
                Labels = [new FinancialLabel { Name = "CORE" }]
            },
            new InvestmentTransaction
            {
                EntryId = 2,
                UserId = 999,
                AssetListingId = 31,
                TradeDate = DateOnly.FromDateTime(_day),
                Type = InvestmentTransactionType.Buy,
                Quantity = 5,
                UnitPrice = 10,
                Currency = "USD"
            });
        db.DividendPayments.AddRange(
            Payment(_owner, _day, "USD", 10.123456m, "Quarterly"),
            Payment(_owner, _day.AddDays(2), "USD", 2.222222m, "Special"),
            Payment(_owner, _day.AddDays(1), "EUR", 3.125m, "Quarterly"),
            Payment(_owner, _day.AddDays(-1), "USD", 100m, "Quarterly"),
            Payment(999, _day, "USD", 500m, "Quarterly"));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        Authorize("owner", _owner, UserRole.User);
    }

    private static DividendPayment Payment(int owner, DateTime date, string currency, decimal amount, string notes) => new()
    {
        UserId = owner,
        AssetListingId = 31,
        PaymentDate = DateOnly.FromDateTime(date),
        Currency = currency,
        Amount = amount,
        Notes = notes
    };
}