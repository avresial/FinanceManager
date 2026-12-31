using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

[Trait("Category", "Integration")]
public class TransactionLogPriceRecoveryTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 641;
    private const long _listing = 1;
    private static readonly DateTime _day = new(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<IInvestmentPriceProvider> _priceProvider = new();
    private TestDatabase? _database;

    // The price provider mock is per instance, so the host is too.
    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
        if (descriptor is not null)
            services.Remove(descriptor);
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);
        services.RemoveAll<IInvestmentPriceProvider>();
        _priceProvider.Setup(x => x.GetStoredPricesInTargetCurrencyAsync(It.IsAny<IReadOnlyCollection<(long, DateTime)>>(),
            It.IsAny<Currency>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<(long, DateTime), decimal>());
        services.AddSingleton(_priceProvider.Object);
    }

    private AppDbContext Db => _database!.Context;

    // Two unpriced trades a day apart, the newer one labelled, plus a priced one; the feed lists them newest first.
    private async Task SeedAsync(CancellationToken ct)
    {
        Db.AssetListings.Add(new AssetListing
        {
            Id = _listing,
            Asset = new Asset { Id = 1, Name = "Asset" },
            Ticker = "HIST",
            ExchangeMic = "XWAR",
            ExchangeName = "Warsaw",
            TradingCurrency = "PLN"
        });
        var label = new FinancialLabel { Name = "Long term" };
        Db.InvestmentTransactions.AddRange(
            Trade(1, _day, 0m, label),
            Trade(2, _day.AddDays(-1), 0m),
            Trade(3, _day.AddDays(-2), 40m));
        await Db.SaveChangesAsync(ct);
        Db.ChangeTracker.Clear();
        Authorize("owner", _owner, UserRole.User);
    }

    private static InvestmentTransaction Trade(long id, DateTime date, decimal price, FinancialLabel? label = null) => new()
    {
        EntryId = id,
        UserId = _owner,
        AssetListingId = _listing,
        TradeDate = DateOnly.FromDateTime(date),
        Type = InvestmentTransactionType.Buy,
        Quantity = 2,
        UnitPrice = price,
        Currency = "PLN",
        Labels = label is null ? [] : [label]
    };

    private Task<TransactionHistoryPage> ReadPage(int pageSize, CancellationToken ct) =>
        new TransactionLogHttpClient(Client).GetItemsPage(_owner, new TransactionLogQuery(_day.AddDays(-5), _day.AddDays(1), pageSize), ct);

    private static decimal PriceOf(TransactionHistoryPage page, long id) =>
        page.Items.OfType<InvestmentTransactionHistoryItem>().Single(item => item.EntryId == id).Transaction.UnitPrice;

    [Fact]
    public async Task MissingPriceOnThePage_IsRecoveredReturnedAndSaved_AndTradesBeyondThePageAreLeftAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        _priceProvider
            .Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(150m);

        var page = await ReadPage(1, ct);

        Assert.Equal(150m, PriceOf(page, 1));
        _priceProvider.Verify(x => x.GetStoredPricesInTargetCurrencyAsync(
            It.Is<IReadOnlyCollection<(long, DateTime)>>(requests => requests.Count == 1 && requests.Single().Equals(ValueTuple.Create(_listing, _day))),
            It.Is<Currency>(c => c.ShortName == "PLN"), It.IsAny<CancellationToken>()), Times.Once);
        _priceProvider.Verify(x => x.GetPriceInTargetCurrencyAsync(_listing, It.Is<Currency>(c => c.ShortName == "PLN"), _day, It.IsAny<CancellationToken>()), Times.Once);
        _priceProvider.VerifyNoOtherCalls();
        Db.ChangeTracker.Clear();
        var stored = await Db.InvestmentTransactions.Include(t => t.Labels).OrderBy(t => t.EntryId).ToListAsync(ct);
        Assert.Equal([150m, 0m, 40m], stored.Select(t => t.UnitPrice));
        Assert.Equal("Long term", Assert.Single(stored[0].Labels).Name);
    }

    [Fact]
    public async Task WithoutRecovery_TheStoredPricesAreReturned_AndTheProviderIsNeverAsked()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);

        var page = TransactionLogHttpClient.ToHistoryPage(
            await new TransactionLogHttpClient(Client).GetItemsPageDto(_owner, TransactionLogQuery.Latest(10), ct, recoverPrices: false));

        Assert.Equal([0m, 0m, 40m], new[] { 1L, 2L, 3L }.Select(id => PriceOf(page, id)));
        _priceProvider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RereadingARecoveredPage_DoesNotCallTheProviderAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        _priceProvider
            .Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(150m);

        await ReadPage(100, ct);
        var again = await ReadPage(100, ct);

        Assert.Equal([150m, 150m, 40m], new[] { 1L, 2L, 3L }.Select(id => PriceOf(again, id)));
        _priceProvider.Verify(x => x.GetPriceInTargetCurrencyAsync(It.IsAny<long>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ProviderFailure_StillReturnsThePage_WithTheTradeUnpriced()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        _priceProvider
            .Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), _day, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Provider down"));
        _priceProvider
            .Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), _day.AddDays(-1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(120m);

        var page = await ReadPage(100, ct);

        Assert.Equal((0m, 120m, 40m), (PriceOf(page, 1), PriceOf(page, 2), PriceOf(page, 3)));
        Db.ChangeTracker.Clear();
        Assert.Equal([0m, 120m, 40m], await Db.InvestmentTransactions.OrderBy(t => t.EntryId).Select(t => t.UnitPrice).ToListAsync(ct));
    }

    [Fact]
    public async Task EditSavedWhileThePriceIsFetched_IsKept()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        QuoteAfterEditing(trade => trade.Quantity = 5m);

        await ReadPage(1, ct);

        Db.ChangeTracker.Clear();
        var stored = await Db.InvestmentTransactions.SingleAsync(t => t.EntryId == 1, ct);
        Assert.Equal((5m, 150m), (stored.Quantity, stored.UnitPrice));
    }

    [Theory]
    [InlineData("price", 77, 0)]
    [InlineData("date", 0, -3)]
    public async Task PriceOrQuotedFieldsChangedWhileThePriceIsFetched_AreNotOverwritten(string edit, decimal expectedPrice, int expectedDayShift)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(ct);
        QuoteAfterEditing(trade =>
        {
            if (edit == "price") trade.UnitPrice = 77m;
            else trade.TradeDate = trade.TradeDate.AddDays(-3);
        });

        await ReadPage(1, ct);

        Db.ChangeTracker.Clear();
        var stored = await Db.InvestmentTransactions.SingleAsync(t => t.EntryId == 1, ct);
        Assert.Equal((expectedPrice, DateOnly.FromDateTime(_day).AddDays(expectedDayShift)), (stored.UnitPrice, stored.TradeDate));
    }

    // Saves an edit to trade 1, as a concurrent request would, while the provider is still fetching its price.
    private void QuoteAfterEditing(Action<InvestmentTransaction> edit) => _priceProvider
        .Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
        .Returns(() =>
        {
            var trade = Db.InvestmentTransactions.Single(t => t.EntryId == 1);
            edit(trade);
            Db.SaveChanges();
            Db.ChangeTracker.Clear();
            return Task.FromResult(150m);
        });

    public override void Dispose()
    {
        _database?.Dispose();
        base.Dispose();
    }
}