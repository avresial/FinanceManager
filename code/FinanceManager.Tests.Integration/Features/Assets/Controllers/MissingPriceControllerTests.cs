using FinanceManager.Components.Features.Administration.HttpClients;
using FinanceManager.Domain.Assets.Dtos;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Infrastructure.Persistence;
using FinanceManager.Tests.Integration.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace FinanceManager.Tests.Integration.Features.Assets.Controllers;

[Trait("Category", "Integration")]
public sealed class MissingPriceControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _url = "api/admin/assets/prices/missing/2026-09";
    private TestDatabase _database = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        _database = new TestDatabase();
        services.AddSingleton(_database.Context);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task OnlyAdminsCanReadOrChangeMissingPrices(bool signedIn, HttpStatusCode expected)
    {
        if (signedIn) Authorize("user", 2, UserRole.User);
        else ClearAuthorization();

        using var read = await Client.GetAsync(_url, Ct);
        using var write = await Client.PutAsJsonAsync(_url + "/decisions",
            new MissingPriceDecisions(true, [new("XNAS", new(2026, 9, 1))], []), Ct);
        Assert.Equal(expected, read.StatusCode);
        Assert.Equal(expected, write.StatusCode);
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("2026-9")]
    [InlineData("9999-12")]
    public async Task InvalidMonthIsBadRequest(string month)
    {
        Authorize("admin", 1, UserRole.Admin);
        using var read = await Client.GetAsync($"api/admin/assets/prices/missing/{month}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, read.StatusCode);
    }

    [Fact]
    public async Task TypedClientReadsAndUndoesAdminDecisions()
    {
        var day = new DateOnly(2000, 1, 3);
        var listing = new AssetListing { Ticker = "HTTPTEST", TradingCurrency = "USD", ExchangeMic = "XNAS" };
        _database.Context.Assets.Add(new() { Name = "Invented HTTP test fund", Listings = [listing] });
        _database.Context.InvestmentTransactions.AddRange(
            new InvestmentTransaction { AssetListing = listing, UserId = 2, Type = InvestmentTransactionType.Buy, TradeDate = day, Quantity = 1, Currency = "USD" },
            new InvestmentTransaction { AssetListing = listing, UserId = 2, Type = InvestmentTransactionType.Sell, TradeDate = day.AddDays(1), Quantity = 1, Currency = "USD" });
        _database.Context.PriceQuotes.Add(new()
        {
            AssetListing = listing,
            Price = 1,
            Currency = "USD",
            QuoteType = PriceQuoteType.EndOfDay,
            PriceTime = day.AddDays(-3).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
        });
        await _database.Context.SaveChangesAsync(Ct);

        Authorize("admin", 1, UserRole.Admin);
        var client = new AssetHttpClient(Client, NullLogger<AssetHttpClient>.Instance);
        var result = await client.GetMissingPrices(day, Ct);
        Assert.Equal(day, Assert.Single(Assert.Single(result.Groups).Days).Day);

        var decisions = new MissingPriceDecisions(true, [new("XNAS", day)], [new(listing.Id, day)]);
        await client.SaveMissingPriceDecisions(day, decisions, Ct);
        result = await client.GetMissingPrices(day, Ct);
        Assert.Empty(result.Groups);
        Assert.Equal(decisions.Closures.Single(), Assert.Single(result.Closures));
        Assert.Equal(decisions.AcceptedDays.Single(), Assert.Single(result.AcceptedDays));

        await client.SaveMissingPriceDecisions(day, decisions with { Apply = false }, Ct);
        result = await client.GetMissingPrices(day, Ct);
        Assert.Equal(day, Assert.Single(Assert.Single(result.Groups).Days).Day);
        Assert.Empty(result.Closures);
        Assert.Empty(result.AcceptedDays);
    }

    [Theory]
    [InlineData("""{"closures":[],"acceptedDays":[]}""")]
    [InlineData("""{"apply":true,"closures":null,"acceptedDays":[]}""")]
    public async Task MissingDecisionFieldsAreBadRequest(string json)
    {
        Authorize("admin", 1, UserRole.Admin);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await Client.PutAsync(_url + "/decisions", content, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TooManyDecisionsAreRefusedBeforeAccessingTargets()
    {
        Authorize("admin", 1, UserRole.Admin);
        using var response = await Client.PutAsJsonAsync(_url + "/decisions", new MissingPriceDecisions(true, [],
            [.. Enumerable.Range(1, MissingPriceDecisions.MaxRows + 1).Select(id =>
                new AcceptedPriceDay(id, new(2026, 9, 1)))]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("10000", await response.Content.ReadAsStringAsync(Ct));
    }
}