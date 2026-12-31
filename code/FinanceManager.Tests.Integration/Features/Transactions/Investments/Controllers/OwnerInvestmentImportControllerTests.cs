using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Components.Features.Dashboard.Models;
using FinanceManager.Components.Features.MoneyFlow.HttpClients;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Transactions.Import;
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
    private readonly Mock<IInvestmentInstrumentDiscoveryService> _discovery = new();

    protected override bool ReuseApplicationHost => false;

    protected override void ConfigureServices(IServiceCollection services)
    {
        _database = new TestDatabase();
        services.RemoveAll<DbContextOptions<AppDbContext>>();
        services.AddSingleton(_database.Context);
        _discovery.Setup(x => x.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<InstrumentDiscoveryResultDto>());
        services.RemoveAll<IInvestmentInstrumentDiscoveryService>();
        services.AddSingleton(_discovery.Object);
        var prices = new Mock<IInvestmentPriceProvider>();
        prices.Setup(x => x.GetPriceInTargetCurrencyAsync(_listing, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(150m);
        services.RemoveAll<IInvestmentPriceProvider>();
        services.AddSingleton(prices.Object);
    }

    [Fact]
    public async Task ReimportAfterHistoryRecoversPriceOffersReviewWithoutDuplicatingOrMatchingAnotherOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedOwnerAsync(_owner, ct);
        var db = _database!.Context;
        db.AssetListings.Add(new AssetListing
        {
            Id = _listing,
            Asset = new Asset { Name = "CSV test ETF", Type = AssetType.ETF },
            Ticker = "FMCSV",
            ExchangeMic = "XNAS",
            ExchangeName = "Nasdaq",
            TradingCurrency = "USD"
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
        Authorize($"investment-import-owner-{_owner}", _owner, UserRole.User);
        var row = SampleRow(2, $"listing:{_listing}") with { UnitPrice = 0m };

        async Task<InvestmentImportJobStatus> ImportAsync()
        {
            using var response = await Client.PostAsJsonAsync(_import, new[] { row }, ct);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return await WaitForJobAsync(Assert.IsType<Uri>(response.Headers.Location), ct);
        }

        Assert.Equal(1, (await ImportAsync()).Imported);
        Assert.Equal(1, (await ImportAsync()).ExactMatches);
        var day = _date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        await new TransactionLogHttpClient(Client).GetItemsPage(_owner, new TransactionLogQuery(day.AddDays(-1), day.AddDays(1), 10), ct);
        var owned = db.InvestmentTransactions.AsNoTracking().Where(x => x.UserId == _owner);
        Assert.Equal(150m, (await owned.SingleAsync(ct)).UnitPrice);

        var review = await ImportAsync();
        Assert.Equal(0, review.Imported);
        Assert.Equal(1, Assert.Single(review.Conflicts).ExistingOccurrences);
        Assert.Equal(150m, (await owned.SingleAsync(ct)).UnitPrice);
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
        Assert.Collection(review.Conflicts,
            conflict => Assert.Equal((3, 1), (conflict.Row.RowNumber, conflict.ExistingOccurrences)),
            conflict => Assert.Equal((4, 0), (conflict.Row.RowNumber, conflict.ExistingOccurrences)));

        var resolveRoute = reviewRoute.AbsoluteUri + "/resolve";
        Authorize("other-owner", _other, UserRole.User);
        using var foreignRead = await Client.GetAsync(reviewRoute, ct);
        using var foreignResolve = await Client.PostAsJsonAsync(resolveRoute, new[] { 3 }, ct);
        Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreignResolve.StatusCode);

        Authorize("investment-import-owner", _owner, UserRole.User);
        using var invalidResolution = await Client.PostAsJsonAsync(resolveRoute, new[] { 2 }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResolution.StatusCode);
        using var resolution = await Client.PostAsJsonAsync(resolveRoute, new[] { 4 }, ct);
        Assert.Equal(HttpStatusCode.Accepted, resolution.StatusCode);
        var complete = await WaitForJobAsync(reviewRoute, ct);
        Assert.Equal(1, complete.Imported);
        Assert.Equal(1, complete.SkippedConflicts);
        Assert.Empty(complete.Conflicts);
        using var repeated = await Client.PostAsJsonAsync(resolveRoute, new[] { 4 }, ct);
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);

        var ownerTrades = await db.InvestmentTransactions.AsNoTracking().Where(x => x.UserId == _owner)
            .OrderBy(x => x.EntryId).ToListAsync(ct);
        Assert.Equal(new[] { InvestmentTransactionType.Buy, InvestmentTransactionType.Sell }, ownerTrades.Select(x => x.Type));
        Assert.All(ownerTrades, row => Assert.Equal(_listing, row.AssetListingId));
        Assert.Equal(1, await db.InvestmentTransactions.CountAsync(x => x.UserId == _other, ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportRejectsFilesOverThePlanOrInstrumentLimitBeforeDiscovery(bool exceedsPlan)
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedOwnerAsync(_owner, ct);
        Authorize("investment-import-owner", _owner, UserRole.User);
        var count = exceedsPlan
            ? PricingProvider.GetMaxAllowedEntries(PricingLevel.Free) + 1
            : InvestmentTradeImportService.MaxDistinctInstruments + 1;
        var rows = Enumerable.Range(2, count)
            .Select(number => SampleRow(number, exceedsPlan ? "ONE" : $"TICKER{number}")).ToArray();

        using var response = await Client.PostAsJsonAsync(_import, rows, ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var status = await WaitForJobAsync(Assert.IsType<Uri>(response.Headers.Location), ct);

        Assert.Equal(count, status.Failed);
        Assert.Equal(0, status.Imported);
        Assert.Contains(exceedsPlan ? ImportEntryLimitValidator.LimitExceededMessage : "distinct instrument identifiers",
            Assert.Single(status.Errors));
        _discovery.Verify(x => x.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ImportRejectsAnotherActiveJobForTheSameOwnerAndReleasesTheSlotOnCompletion()
    {
        var ct = TestContext.Current.CancellationToken;
        await SeedOwnerAsync(_owner, ct);
        await SeedOwnerAsync(_other, ct);
        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _discovery.Setup(x => x.SearchAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken token) =>
            {
                searching.TrySetResult();
                await release.Task.WaitAsync(token);
                return Array.Empty<InstrumentDiscoveryResultDto>();
            });
        var rows = new[] { SampleRow(2, "SLOW") };
        Authorize("investment-import-owner", _owner, UserRole.User);
        using var first = await Client.PostAsJsonAsync(_import, rows, ct);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        try
        {
            await searching.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            using var second = await Client.PostAsJsonAsync(_import, rows, ct);
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains("already have an investment import in progress", await second.Content.ReadAsStringAsync(ct));

            Authorize("other-owner", _other, UserRole.User);
            using var other = await Client.PostAsJsonAsync(_import, rows, ct);
            Assert.Equal(HttpStatusCode.Accepted, other.StatusCode);
        }
        finally
        {
            release.TrySetResult();
        }

        Authorize("investment-import-owner", _owner, UserRole.User);
        await WaitForJobAsync(Assert.IsType<Uri>(first.Headers.Location), ct);
        using var retry = await Client.PostAsJsonAsync(_import, rows, ct);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        await WaitForJobAsync(Assert.IsType<Uri>(retry.Headers.Location), ct);
    }

    private async Task SeedOwnerAsync(int id, CancellationToken ct)
    {
        var db = _database!.Context;
        db.Users.Add(new UserDto
        {
            Id = id,
            Login = $"investment-import-owner-{id}",
            Password = "",
            CreationDate = DateTime.UtcNow,
            PricingLevel = PricingLevel.Free
        });
        await db.SaveChangesAsync(ct);
    }

    private static InvestmentTradeImportRow SampleRow(int number, string instrument) =>
        new(number, _date, instrument, InvestmentTransactionTypeDto.Buy, 1.5m, 120m, "USD", "XNAS");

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

    [Fact]
    public async Task InvestmentMappingFieldNamesMustFitTheSharedColumnWithThePrefix()
    {
        const string endpoint = "api/CsvHeaderMapping/SaveMappings?investment=true";
        var ct = TestContext.Current.CancellationToken;
        Authorize("investment-import-owner", _owner, UserRole.User);
        var limit = CsvHeaderMapping.FieldNameMaxLength - "Investment.".Length;

        using var fits = await Client.PostAsJsonAsync(endpoint,
            new SaveMappingRequestDto([new("Long header", new string('F', limit))]), ct);
        using var tooLong = await Client.PostAsJsonAsync(endpoint,
            new SaveMappingRequestDto([new("Long header", new string('F', limit + 1))]), ct);

        fits.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains($"at most {limit} characters", await tooLong.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task CashAndBondMappingsCannotUseTheReservedInvestmentPrefix()
    {
        var ct = TestContext.Current.CancellationToken;
        Authorize("investment-import-owner", _owner, UserRole.User);

        using var response = await Client.PostAsJsonAsync("api/CsvHeaderMapping/SaveMappings",
            new SaveMappingRequestDto([new("Notes", "Investment.Quantity")]), ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("reserved", await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<InvestmentImportJobStatus> WaitForJobAsync(Uri route, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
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