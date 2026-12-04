using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Import.Dtos;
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

namespace FinanceManager.Tests.Integration.Features.Transactions.Investments.Controllers;

[Trait("Category", "Integration")]
public class OwnerInvestmentImportControllerTests(OptionsProvider optionsProvider) : ControllerTests(optionsProvider)
{
    private const string _import = "api/transactions/investment/import";
    private const int _owner = 71;
    private const int _other = 72;
    private const long _listing = 15;
    private static readonly DateOnly _date = new(2026, 2, 1);
    private TestDatabase? _database;

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _database = new TestDatabase();
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.AddSingleton(_database.Context);
        var discovery = new Mock<IInvestmentInstrumentDiscoveryService>();
        discovery.Setup(x => x.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<InstrumentDiscoveryResultDto>());
        services.RemoveAll<IInvestmentInstrumentDiscoveryService>();
        services.AddSingleton(discovery.Object);
    }

    [Fact]
    public async Task ImportWritesOnlyForTheCaller_AndReviewIsOwnerScopedAndSingleUse()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = _database!.Context;
        db.Users.Add(new UserDto
        {
            Id = _owner,
            Login = "investment-import-owner",
            Password = "",
            CreationDate = DateTime.UtcNow,
            PricingLevel = PricingLevel.Basic
        });
        db.Assets.Add(new Asset
        {
            Name = "CSV test ETF",
            Type = AssetType.ETF,
            Listings = [new() { Id = _listing, Ticker = "FMCSV", ExchangeMic = "XNAS", ExchangeName = "Nasdaq", TradingCurrency = "USD" }]
        });
        db.InvestmentTransactions.Add(new InvestmentTransaction
        {
            UserId = _other,
            AssetListingId = _listing,
            TradeDate = _date,
            Currency = "USD",
            Type = InvestmentTransactionType.Buy,
            UnitPrice = 120m,
            Quantity = 1.5m
        });
        await db.SaveChangesAsync(ct);

        Authorize("investment-import-owner", _owner, UserRole.User);
        var trade = new InvestmentTradeImportRow(2, _date, "FMCSV", InvestmentTransactionTypeDto.Buy,
            1.5m, 120m, "USD", "XNAS", Notes: "First buy");
        var missing = trade with { RowNumber = 3, Instrument = "UNRECOGNIZED" };
        using var import = await Client.PostAsJsonAsync(_import, new[] { trade, missing }, ct);
        Assert.Equal(HttpStatusCode.Accepted, import.StatusCode);
        var jobRoute = Assert.IsType<Uri>(import.Headers.Location);
        var first = await WaitForJobAsync(jobRoute, ct);
        Assert.Equal(1, first.Imported);
        Assert.Equal(1, first.Failed);
        Assert.Equal(0, first.ExactMatches);
        Assert.Contains("CSV row 3 (UNRECOGNIZED)", Assert.Single(first.Errors));

        var surplus = trade with { RowNumber = 3, Notes = "Additional occurrence" };
        var separate = trade with { RowNumber = 4, Type = InvestmentTransactionTypeDto.Sell };
        using var duplicate = await Client.PostAsJsonAsync(_import, new[] { trade, surplus, separate }, ct);
        Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
        var reviewRoute = Assert.IsType<Uri>(duplicate.Headers.Location);
        var review = await WaitForJobAsync(reviewRoute, ct);
        Assert.Equal(0, review.Imported);
        Assert.Equal(1, review.ExactMatches);
        Assert.Equal(new[] { 3, 4 }, review.Conflicts.Select(x => x.RowNumber));

        var resolveRoute = reviewRoute.AbsoluteUri + "/resolve";
        Authorize("other-owner", _other, UserRole.User);
        using var foreignRead = await Client.GetAsync(reviewRoute, ct);
        using var foreignResolve = await Client.PostAsJsonAsync(resolveRoute, new[] { 3 }, ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignResolve.StatusCode);

        Authorize("investment-import-owner", _owner, UserRole.User);
        using var invalidResolution = await Client.PostAsJsonAsync(resolveRoute, new[] { 2 }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResolution.StatusCode);
        using var resolution = await Client.PostAsJsonAsync(resolveRoute, new[] { 3 }, ct);
        Assert.Equal(HttpStatusCode.Accepted, resolution.StatusCode);
        var complete = await WaitForJobAsync(reviewRoute, ct);
        Assert.Equal(1, complete.Imported);
        Assert.Equal(1, complete.SkippedConflicts);
        Assert.Empty(complete.Conflicts);
        using var repeated = await Client.PostAsJsonAsync(resolveRoute, new[] { 3 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var ownerTrades = await db.InvestmentTransactions.AsNoTracking().Where(x => x.UserId == _owner)
            .OrderBy(x => x.EntryId).ToListAsync(ct);
        Assert.Equal(new[] { "First buy", "Additional occurrence" }, ownerTrades.Select(x => x.Description));
        Assert.All(ownerTrades, row =>
        {
            Assert.Equal(_listing, row.AssetListingId);
            Assert.Equal(InvestmentTransactionType.Buy, row.Type);
        });
        Assert.Equal(1, await db.InvestmentTransactions.CountAsync(x => x.UserId == _other, ct));
    }

    [Fact]
    public async Task InvestmentMappingsDoNotDisplaceCashOrBondSuggestions()
    {
        const string endpoint = "api/CsvHeaderMapping";
        var ct = TestContext.Current.CancellationToken;
        Authorize("investment-import-owner", _owner, UserRole.User);
        var legacy = new SaveMappingRequestDto([new("Broker amount", "ValueChange"), new("Security ID", "Bond")]);
        var investment = new SaveMappingRequestDto([new("Broker amount", "Quantity"), new("Security ID", "Instrument")]);

        using var saveLegacy = await Client.PostAsJsonAsync(endpoint + "/SaveMappings", legacy, ct);
        using var saveInvestment = await Client.PostAsJsonAsync(endpoint + "/SaveMappings?investment=true", investment, ct);
        saveLegacy.EnsureSuccessStatusCode();
        saveInvestment.EnsureSuccessStatusCode();

        string[] headers = ["Broker amount", "Security ID"];
        using var legacyResponse = await Client.PostAsJsonAsync(endpoint + "/SuggestMappings", headers, ct);
        using var investmentResponse = await Client.PostAsJsonAsync(endpoint + "/SuggestMappings?investment=true", headers, ct);
        legacyResponse.EnsureSuccessStatusCode();
        investmentResponse.EnsureSuccessStatusCode();

        var legacySuggestions = await legacyResponse.Content.ReadFromJsonAsync<List<HeaderMappingResultDto>>(ct);
        var investmentSuggestions = await investmentResponse.Content.ReadFromJsonAsync<List<HeaderMappingResultDto>>(ct);
        Assert.Equal(["ValueChange", "Bond"], legacySuggestions!.Select(x => x.MappedFieldName));
        Assert.Equal(["Quantity", "Instrument"], investmentSuggestions!.Select(x => x.MappedFieldName));
    }

    private async Task<InvestmentImportJobStatus> WaitForJobAsync(Uri route, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var status = await Client.GetFromJsonAsync<InvestmentImportJobStatus>(route, timeout.Token);
            Assert.NotNull(status);
            if (status.IsComplete)
                return status;
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }
}