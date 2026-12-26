using FinanceManager.Components.Features.Dashboard.HttpClients;
using FinanceManager.Components.Features.Portfolio.HttpClients;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Features.Assets.Repositories;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Assets.Controllers;

[Trait("Category", "Integration")]
public class ManualPriceControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const int _owner = 1415;
    private const int _usd = 1;
    private const long _listing = 1415;
    private static readonly DateTime _date = MarketCalendar.LastMarketDay(DateTime.UtcNow.Date.AddDays(-3));
    private static readonly DateOnly _day = DateOnly.FromDateTime(_date);
    private TestDatabase? _database;

    protected override bool ReuseApplicationHost => false;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualPrice_WinsInValuationsAndTheCachedDashboard_UntilItIsRemoved(bool manualFirst)
    {
        await SeedHolding();
        if (!manualFirst) await SaveMarketPrice(100m);
        else await SaveManualPrice(120m);
        await AssertUnitPrice(manualFirst ? 120m : 100m);

        if (manualFirst) await SaveMarketPrice(100m);
        else await SaveManualPrice(120m);
        await AssertUnitPrice(120m);

        Assert.Equal(HttpStatusCode.NoContent, (await Remove(_day)).StatusCode);
        await AssertUnitPrice(100m);
        Assert.Equal(HttpStatusCode.NotFound, (await Remove(_day)).StatusCode);
    }

    [Fact]
    public async Task MixedBulkRequest_SavesGoodRowsAndNamesRefusedOnes()
    {
        await SeedHolding();
        await SaveMarketPrice(100m);
        Authorize("admin", 1, UserRole.Admin);
        var earlier = DateOnly.FromDateTime(MarketCalendar.LastMarketDay(_date.AddDays(-1)));

        using var response = await Client.PostAsJsonAsync("api/admin/assets/prices/manual", new ManualPricesRequest(
            [new(_listing, _day, 120m, "USD"), new(999, _day, 5m, "USD"), new(_listing, earlier, 5m, "EUR"), new(_listing, earlier, 110m, "USD")]), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"reason\":\"UnknownListing\"", await response.Content.ReadAsStringAsync(Ct));
        var result = (await response.Content.ReadFromJsonAsync<ManualPricesResult>(Ct))!;
        Assert.Equal(2, result.Saved);
        Assert.Equal([(1, 999L, _day, ManualPriceRefusal.UnknownListing), (2, _listing, earlier, ManualPriceRefusal.WrongCurrency)],
            result.Refused.Select(x => (x.Row, x.ListingId, x.Day, x.Reason)));
        Assert.Equal([110m, 120m], await _database!.Context.PriceQuotes.AsNoTracking()
            .Where(x => x.QuoteType == PriceQuoteType.Manual).Select(x => x.Price).Order().ToListAsync(Ct));
        await AssertUnitPrice(120m);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"prices":[null]}""")]
    public async Task UnreadableBulkRequest_IsBadRequest(string json)
    {
        Authorize("admin", 1, UserRole.Admin);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync("api/admin/assets/prices/manual", content, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BulkRequestOverTheLimit_IsBadRequest()
    {
        Authorize("admin", 1, UserRole.Admin);
        using var response = await Client.PostAsJsonAsync("api/admin/assets/prices/manual",
            new ManualPricesRequest([.. Enumerable.Repeat(new ManualPriceRow(_listing, _day, 1m), ManualPricesRequest.MaxRows + 1)]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SinglePrice_IsRefusedWithAReason()
    {
        await SeedHolding();
        Authorize("admin", 1, UserRole.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await PostSingle(999, new(1m, _date))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostSingle(_listing, new(-1m, _date))).StatusCode);
        using var future = await PostSingle(_listing, new(1m, DateTimeOffset.UtcNow.AddDays(1)));
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        Assert.Contains("future", await future.Content.ReadAsStringAsync(Ct));
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Forbidden)]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    public async Task OnlyAdministrators_CanSaveOrRemove(bool signedIn, HttpStatusCode expected)
    {
        if (signedIn) Authorize("user", 2, UserRole.User);
        else ClearAuthorization();

        Assert.Equal(expected, (await PostSingle(_listing, new(1m, _date))).StatusCode);
        Assert.Equal(expected, (await Client.PostAsJsonAsync("api/admin/assets/prices/manual",
            new ManualPricesRequest([new(_listing, _day, 1m)]), Ct)).StatusCode);
        Assert.Equal(expected, (await Client.DeleteAsync(RemovalUrl(_day), Ct)).StatusCode);
    }

    private async Task SeedHolding()
    {
        var db = _database!.Context;
        db.Currencies.Add(new Currency(_usd, "USD", "$"));
        db.Assets.Add(new Asset
        {
            Id = 1415,
            Name = "Test fund",
            Type = AssetType.ETF,
            Listings = [new() { Id = _listing, Ticker = "MANL", ExchangeMic = "XNAS", ExchangeName = "Nasdaq", TradingCurrency = "USD", PriceMultiplier = 1m }]
        });
        db.InvestmentTransactions.Add(new()
        {
            UserId = _owner,
            AssetListingId = _listing,
            Type = InvestmentTransactionType.Buy,
            Quantity = 1m,
            UnitPrice = 90m,
            Currency = "USD",
            TradeDate = _day
        });
        await db.SaveChangesAsync(Ct);
    }

    // The way an automatic update saves prices, which does not refresh cached values by itself.
    private Task SaveMarketPrice(decimal price) => new PriceQuoteRepository(_database!.Context).UpsertRange([new()
    {
        AssetListingId = _listing,
        Provider = MarketDataProvider.AlphaVantage,
        QuoteType = PriceQuoteType.EndOfDay,
        Price = price,
        Currency = "USD",
        PriceTime = new DateTimeOffset(_date, TimeSpan.Zero)
    }], Ct);

    private async Task SaveManualPrice(decimal price)
    {
        Authorize("admin", 1, UserRole.Admin);
        using var response = await PostSingle(_listing, new(price, new DateTimeOffset(_date, TimeSpan.Zero)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private Task<HttpResponseMessage> PostSingle(long listingId, ManualPriceRequest request) =>
        Client.PostAsJsonAsync($"api/admin/assets/listings/{listingId}/prices/manual", request, Ct);

    private Task<HttpResponseMessage> Remove(DateOnly day)
    {
        Authorize("admin", 1, UserRole.Admin);
        return Client.DeleteAsync(RemovalUrl(day), Ct);
    }

    private static string RemovalUrl(DateOnly day) => $"api/admin/assets/listings/{_listing}/prices/manual/{day:yyyy-MM-dd}";

    // One unit is held, so every value is the unit price.
    private async Task AssertUnitPrice(decimal expected)
    {
        Authorize("owner", _owner, UserRole.User);
        var price = await Client.GetFromJsonAsync<ListingPriceDto>($"api/investments/instruments/listings/{_listing}/price?asOf={_day:yyyy-MM-dd}", Ct);
        Assert.Equal(expected, price!.LatestPrice);

        var series = await new InvestmentValuationHttpClient(Client).GetValueSeriesAsync(_usd, _date, _date.AddDays(1));
        Assert.Equal([expected, expected], series.Values);

        var today = DateTime.UtcNow.Date;
        var overview = await new DashboardHttpClient(Client).GetOverview(_owner, _usd, today.AddDays(-14), today.AddDays(1).AddTicks(-1));
        Assert.Equal(expected, overview!.NetWorthSeries[^1].Value);
        Assert.Equal(expected, Assert.Single(overview.AssetsPerPosition).Value);
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
        GC.SuppressFinalize(this);
    }
}