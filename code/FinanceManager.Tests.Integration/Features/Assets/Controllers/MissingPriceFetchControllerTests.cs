using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Application.Shared.ExternalServices;
using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Shared.ExternalServices.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Assets.Controllers;

[Trait("Category", "Integration")]
public sealed class MissingPriceFetchControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _url = "api/admin/assets/prices/missing-fetch";
    private static readonly DateOnly _month = new(2000, 1, 1);
    private static readonly DateOnly _day = new(2000, 1, 3);
    private DbContextOptions<AppDbContext> _database = null!;
    private WaitingSource _source = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The run is kept in the host, so every test needs its own.
    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        // The worker and the requests run at the same time, so each scope gets its own context.
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString(), new InMemoryDatabaseRoot());
        builder.UseOpenIddict();
        _database = builder.Options;
        _source = new();
        var config = new Mock<IExternalServiceConfigService>();
        config.Setup(x => x.GetServiceAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExternalServiceConfiguration { IsEnabled = true, ApiKey = "invented-key" });
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.RemoveAll<AppDbContext>();
        services.AddScoped(_ => new AppDbContext(_database));
        services.RemoveAll<IStockPriceSource>();
        services.AddSingleton<IStockPriceSource>(_source);
        services.RemoveAll<IExternalServiceConfigService>();
        services.AddSingleton(config.Object);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task OnlyAdminsCanStartReadOrStop(bool signedIn, HttpStatusCode expected)
    {
        if (signedIn) Authorize("user", 2, UserRole.User);
        else ClearAuthorization();

        using var start = await Client.PostAsJsonAsync(_url, Request(1), Ct);
        using var read = await Client.GetAsync(_url, Ct);
        using var stop = await Client.DeleteAsync($"{_url}/{Guid.NewGuid()}", Ct);
        Assert.All([start, read, stop], response => Assert.Equal(expected, response.StatusCode));
    }

    [Fact]
    public async Task TypedClientStartsFollowsAndStopsOneRunFromTwoBrowsers()
    {
        var listingId = await Seed();
        Authorize("admin", 1, UserRole.Admin);
        var first = new AssetHttpClient(Client, NullLogger<AssetHttpClient>.Instance);
        var second = new AssetHttpClient(Client, NullLogger<AssetHttpClient>.Instance);
        Assert.Null(await first.GetMissingPriceFetch(Ct));

        var started = await first.StartMissingPriceFetch(Request(listingId), Ct);
        Assert.Equal((1, 0, MarketDataProvider.Eodhd, _month), (started.TotalDays, started.DoneDays, started.Provider, started.Month));
        await _source.Asked.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        Assert.Equal(started.Id, (await second.GetMissingPriceFetch(Ct))!.Id);

        var refused = await Assert.ThrowsAsync<AssetRequestRejectedException>(() => second.StartMissingPriceFetch(Request(listingId), Ct));
        Assert.Contains("already being fetched", refused.Message);
        using var conflict = await Client.PostAsJsonAsync(_url, Request(listingId), Ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("already being fetched", await conflict.Content.ReadAsStringAsync(Ct));

        var stopped = await second.StopMissingPriceFetch(started.Id, Ct);
        Assert.Equal(MissingPriceFetchState.Stopped, stopped.State);

        _source.Release.SetResult();
        started = await first.StartMissingPriceFetch(Request(listingId), Ct);
        var status = started;
        for (var attempt = 0; status.FinishedAt is null && attempt < 400; attempt++)
        {
            await Task.Delay(25, Ct);
            status = (await first.GetMissingPriceFetch(Ct))!;
        }

        Assert.Equal((started.Id, MissingPriceFetchState.Completed, 1), (status.Id, status.State, status.FilledDays));
        Assert.Empty((await first.GetMissingPrices(_month, Ct)).Groups);
    }

    [Fact]
    public async Task SourceGroupFetchDoesNotIncludeUnknownGaps()
    {
        var listingId = await Seed();
        Authorize("admin", 1, UserRole.Admin);
        var client = new AssetHttpClient(Client, NullLogger<AssetHttpClient>.Instance);

        var refused = await Assert.ThrowsAsync<AssetRequestRejectedException>(() =>
            client.StartMissingPriceFetch(Request(listingId) with { SourceGroup = MarketDataProvider.Eodhd }, Ct));

        Assert.Contains("no missing price", refused.Message);
        Assert.Null(await client.GetMissingPriceFetch(Ct));
    }

    [Fact]
    public async Task RequestsThatCannotBeCarriedOutAreBadRequests()
    {
        Authorize("admin", 1, UserRole.Admin);
        var client = new AssetHttpClient(Client, NullLogger<AssetHttpClient>.Instance);
        var refused = await Assert.ThrowsAsync<AssetRequestRejectedException>(() => client.StartMissingPriceFetch(Request(1) with { Month = _day }, Ct));
        Assert.Contains("first day", refused.Message);

        string[] bodies = ["{}", """{"month":"2000-01-01","provider":3}""", """{"month":"2000-13-01","provider":3,"listingIds":[1]}""", """{"provider":3,"listingIds":[1]}"""];
        foreach (var body in bodies)
        {
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await Client.PostAsync(_url, content, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var tooMany = await Client.PostAsJsonAsync(_url,
            Request([.. Enumerable.Range(1, MissingPriceFetchRequest.MaxListings + 1).Select(id => (long)id)]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("5000", await tooMany.Content.ReadAsStringAsync(Ct));

        using var unknown = await Client.DeleteAsync($"{_url}/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private static MissingPriceFetchRequest Request(params long[] ids) => new(_month, MarketDataProvider.Eodhd, ids);

    private async Task<long> Seed()
    {
        var listing = new AssetListing
        {
            Ticker = "FETCHTEST",
            TradingCurrency = "USD",
            ExchangeMic = "XTST",
            MarketDataSymbols = [new() { Provider = MarketDataProvider.Eodhd, Symbol = "FETCHTEST" }]
        };
        await using AppDbContext db = new(_database);
        db.Assets.Add(new() { Name = "Invented fetch fund", Listings = [listing] });
        db.InvestmentTransactions.AddRange(
            new InvestmentTransaction { AssetListing = listing, UserId = 2, Type = InvestmentTransactionType.Buy, TradeDate = _day, Quantity = 1, Currency = "USD" },
            new InvestmentTransaction { AssetListing = listing, UserId = 2, Type = InvestmentTransactionType.Sell, TradeDate = _day.AddDays(1), Quantity = 1, Currency = "USD" });
        await db.SaveChangesAsync(Ct);
        return listing.Id;
    }

    private sealed class WaitingSource : IStockPriceSource
    {
        public string Name => "Waiting";
        public MarketDataProvider? Provider => MarketDataProvider.Eodhd;
        public int Priority => 1;
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<StockPrice>> GetDailySeries(string symbol, string isin, DateTime start, DateTime end, Currency currency, CancellationToken ct = default)
        {
            Asked.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return [new() { Isin = isin, Currency = currency, Date = _day.ToDateTime(TimeOnly.MinValue), PricePerUnit = 7m }];
        }
    }
}