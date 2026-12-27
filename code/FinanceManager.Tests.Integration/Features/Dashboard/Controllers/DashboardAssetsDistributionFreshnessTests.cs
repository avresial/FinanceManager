using FinanceManager.Components.Features.Dashboard.HttpClients;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Dashboard.Controllers;

[Trait("Category", "Integration")]
public class DashboardAssetsDistributionFreshnessTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _userId = 7949;

    private const long _listingId = 949;
    private const int _currencyId = 840;
    private static readonly DateTime _end = new(2024, 6, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _start = _end.Date.AddDays(-7);
    private decimal _price = 100m;
    private TestDatabase? _database;
    private readonly Mock<INetWorthService> _netWorth = new();

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);

        // Keep production Dashboard caching, AssetsService and InvestmentValuationService.
        // Only external prices and unrelated overview surfaces are deterministic.
        var prices = new Mock<IInvestmentPriceProvider> { CallBase = true };
        prices.Setup(x => x.GetPricePerUnitAsync(_listingId, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _price);
        services.AddSingleton(prices.Object);
        _netWorth.Setup(x => x.GetNetWorthSeries(_userId, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        services.AddSingleton(_netWorth.Object);
        services.AddSingleton(Mock.Of<IBalanceService>());
        var liabilities = new Mock<ILiabilitiesService>();
        liabilities.Setup(x => x.GetEndLiabilitiesPerType(_userId, It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        liabilities.Setup(x => x.GetEndLiabilitiesPerPosition(_userId, It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .Returns(Array.Empty<NameValueResult>().ToAsyncEnumerable());
        services.AddSingleton(liabilities.Object);
        services.AddSingleton(Mock.Of<ILabelsValueService>());
        services.AddSingleton(Mock.Of<IExpenseDistributionService>());
    }

    [Theory]
    [InlineData(140)]
    [InlineData(0)]
    public async Task Overview_AfterPriceChangesWithinTtl_AgreesWithDirectDistributionAndAccountValue(decimal price)
    {
        await Seed();
        var dashboard = new DashboardHttpClient(Client);
        var initial = await dashboard.GetOverview(_userId, _currencyId, _start, _end);
        Assert.Equal(300m, Assert.Single(initial!.AssetsPerType).Value);
        var currency = new Currency { Id = _currencyId };
        var assets = new AssetsHttpClient(Client);
        var types = await assets.GetEndAssetsPerType(_userId, currency, _end);
        var accounts = await assets.GetEndAssetsPerPosition(_userId, currency, _end);
        Assert.Equal(types.Select(x => (x.Name, x.Value)), initial.AssetsPerType.Select(x => (x.Name, x.Value)));
        Assert.Equal(accounts.Select(x => (x.Name, x.Value)), initial.AssetsPerPosition.Select(x => (x.Name, x.Value)));

        // A provider/cache refresh can change valuation without a user transaction mutation.
        _price = price;
        types = await assets.GetEndAssetsPerType(_userId, currency, _end);
        accounts = await assets.GetEndAssetsPerPosition(_userId, currency, _end);
        var value = await Client.GetFromJsonAsync<decimal>($"api/InvestmentValuation/Value/{_currencyId}/{_end:yyyy-MM-dd}", TestContext.Current.CancellationToken);
        var refreshed = await dashboard.GetOverview(_userId, _currencyId, _start, _end);

        Assert.Equal(price > 0m ? 3m * price : 300m, value);
        Assert.Equal(price > 0m, Assert.Single(types).IsPriced);
        Assert.Equal(value, types.Sum(x => x.Value));
        Assert.Equal(value, accounts.Sum(x => x.Value));
        Assert.Equal(value, refreshed!.AssetsPerType.Sum(x => x.Value));
        Assert.Equal(value, refreshed.AssetsPerPosition.Sum(x => x.Value));
        _netWorth.Verify(x => x.GetNetWorthSeries(_userId, It.IsAny<Currency>(), _start, _end, It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CachedOverview_AfterListingAndTransactionChanges_RefreshesWithoutMutatingOriginal()
    {
        await Seed();
        var dashboard = new DashboardHttpClient(Client);
        var initial = await dashboard.GetOverview(_userId, _currencyId, _start, _end);
        var context = _database!.Context;
        // The breakdown is per held listing, so a renamed listing (not an account) shows up on the next refresh.
        var listing = await context.AssetListings.SingleAsync(x => x.Id == _listingId, TestContext.Current.CancellationToken);
        listing.Ticker = "RENAMED";
        var transaction = await context.InvestmentTransactions.SingleAsync(x => x.UserId == _userId, TestContext.Current.CancellationToken);
        transaction.Quantity = 5m;
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Deliberately retain the aggregate cache to exercise the asset-only refresh after a write.
        // These investment account/transaction reads go directly to their repositories.
        var refreshed = await dashboard.GetOverview(_userId, _currencyId, _start, _end);
        var assets = new AssetsHttpClient(Client);
        var currency = new Currency { Id = _currencyId };
        var types = await assets.GetEndAssetsPerType(_userId, currency, _end);
        var accounts = await assets.GetEndAssetsPerPosition(_userId, currency, _end);

        Assert.Equal(types.Select(x => (x.Name, x.Value)), refreshed!.AssetsPerType.Select(x => (x.Name, x.Value)));
        Assert.Equal(accounts.Select(x => (x.Name, x.Value)), refreshed.AssetsPerPosition.Select(x => (x.Name, x.Value)));
        Assert.Equal(500m, Assert.Single(refreshed.AssetsPerType).Value);
        var refreshedRow = Assert.Single(refreshed.AssetsPerPosition);
        Assert.Equal("RENAMED", refreshedRow.Name);
        Assert.Equal(300m, Assert.Single(initial!.AssetsPerType).Value);
        Assert.Equal("TEST", Assert.Single(initial.AssetsPerPosition).Name);
        _netWorth.Verify(x => x.GetNetWorthSeries(_userId, It.IsAny<Currency>(), _start, _end, It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Overview_WithDifferentIntradayBounds_ReturnsRequestedScope()
    {
        await Seed();
        var dashboard = new DashboardHttpClient(Client);
        await dashboard.GetOverview(_userId, _currencyId, _start, _end);
        var nextEnd = _end.AddHours(1);
        var result = await dashboard.GetOverview(_userId, _currencyId, _start, nextEnd);

        Assert.Equal(nextEnd, result!.EndDate);
        _netWorth.Verify(x => x.GetNetWorthSeries(_userId, It.IsAny<Currency>(), _start, nextEnd, It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private async Task Seed()
    {
        var context = _database!.Context;
        context.Currencies.Add(new Currency(_currencyId, "USD", "$"));
        context.Assets.Add(new Asset { Id = 949, Name = "Test equity", Type = AssetType.Stock });
        context.AssetListings.Add(new AssetListing
        {
            Id = _listingId,
            AssetId = 949,
            Ticker = "TEST",
            ExchangeMic = "XNAS",
            ExchangeName = "Test",
            TradingCurrency = "USD",
            PriceMultiplier = 1m,
            IsActive = true
        });
        context.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = _userId,

            AssetListingId = _listingId,
            Type = InvestmentTransactionType.Buy,
            Quantity = 3m,
            UnitPrice = 100m,
            Currency = "USD",
            TradeDate = new DateOnly(2024, 6, 1)
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Authorize("testuser", _userId, UserRole.User);
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        GC.SuppressFinalize(this);
    }
}