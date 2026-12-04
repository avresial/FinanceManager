using FinanceManager.Application.Assets.Discovery;
using FinanceManager.Application.Identity.Users;
using FinanceManager.Application.Transactions.Import;
using FinanceManager.Application.Transactions.Investments;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Assets.Discovery;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Transactions;

[Trait("Category", "Unit")]
public class InvestmentTradeImportServiceTests
{
    private static readonly DateOnly _date = new(2026, 2, 1);
    private readonly Mock<IInvestmentInstrumentSearchService> _search = new();
    private readonly Mock<IInstrumentImportService> _instrumentImport = new();
    private readonly Mock<IInvestmentTransactionRepository> _trades = new();
    private readonly Mock<IInvestmentTransactionService> _writer = new();
    private readonly Mock<IUserPlanVerifier> _plan = new();
    private readonly List<InvestmentTransaction> _existing = [];

    public InvestmentTradeImportServiceTests()
    {
        _search.Setup(x => x.SearchAsync("SPY", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Listing(15, "XNAS"), Listing(16, "XNYS")]);
        _trades.Setup(x => x.GetByUser(7, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _existing);
        _plan.Setup(x => x.CanAddMoreEntries(7, It.IsAny<int>())).ReturnsAsync(true);
        _writer.Setup(x => x.AddOwnerAsync(It.IsAny<CreateInvestmentTradeRequest>(), 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateInvestmentTradeRequest row, long user, CancellationToken _) =>
                new InvestmentTransactionDto(1, user, row.AssetListingId ?? 17, row.Type, row.Quantity,
                    row.UnitPrice, row.Currency, row.TradeDate, row.Fee, row.Notes));
        _writer.Setup(x => x.AddDiscoveredOwnerAsync(It.IsAny<CreateInvestmentTradeRequest>(), 7,
                It.IsAny<InstrumentDiscoveryResultDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateInvestmentTradeRequest row, long user, InstrumentDiscoveryResultDto _, CancellationToken _) =>
                new InvestmentTransactionDto(1, user, 17, row.Type, row.Quantity,
                    row.UnitPrice, row.Currency, row.TradeDate, row.Fee, row.Notes));
    }

    [Fact]
    public async Task CountsExactOccurrencesAndHoldsOnlySurplusInTheOverlappingListingDay()
    {
        _existing.Add(Existing());
        var service = Service();
        var ct = TestContext.Current.CancellationToken;

        var result = await service.ImportAsync(7,
            [Row(2), Row(3), Row(4) with { Type = InvestmentTransactionTypeDto.Sell },
             Row(5) with { ExchangeMic = "XNYS" }, Row(6) with { TradeDate = _date.AddDays(1) }], ct);

        Assert.Equal(1, result.ExactMatches);
        Assert.Equal(2, result.Imported);
        Assert.Equal(new[] { 3, 4 }, result.Conflicts.Select(x => x.Trade.Row.RowNumber));
        Assert.Empty(result.Errors);
        _writer.Verify(x => x.AddOwnerAsync(It.Is<CreateInvestmentTradeRequest>(r => r.AssetListingId == 16), 7, ct), Times.Once);

        // A second occurrence added after the initial review satisfies the selected duplicate.
        _existing.Add(Existing());
        var completed = await service.ResolveAsync(7, result, new HashSet<int> { 3, 4 }, ct);
        Assert.Equal(3, completed.Imported);
        Assert.Empty(completed.Conflicts);
        _writer.Verify(x => x.AddOwnerAsync(It.Is<CreateInvestmentTradeRequest>(r =>
            r.AssetListingId == 15 && r.Type == InvestmentTransactionTypeDto.Sell), 7, ct), Times.Once);
    }

    [Fact]
    public async Task UnrelatedTradesDoNotRequireReviewAndUnresolvedRowsAreReported()
    {
        _existing.Add(Existing());
        _search.Setup(x => x.SearchAsync("MISSING", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var ct = TestContext.Current.CancellationToken;

        var result = await Service().ImportAsync(7, [Row(2) with { Fee = 1m }, Row(3) with { ExchangeMic = null },
            Row(4) with { Instrument = "MISSING" }], ct);

        Assert.Equal(1, result.Imported);
        Assert.Equal(2, result.Failed);
        Assert.Empty(result.Conflicts);
        Assert.Contains("CSV row 3 (SPY): Several listings matched", result.Errors[0]);
        Assert.Contains("CSV row 4 (MISSING): No active listing matched", result.Errors[1]);
        _writer.Verify(x => x.AddOwnerAsync(It.IsAny<CreateInvestmentTradeRequest>(), 7, ct), Times.Once);
    }

    [Fact]
    public async Task DiscoveryResultsForTheSameCatalogListingAreNotAmbiguous()
    {
        _existing.Add(Existing());
        var local = Listing(15, "XNAS");
        var discoveredInstrument = new InstrumentDiscoveryResultDto { Ticker = "SPY", TradingCurrency = "USD" };
        var external = local with
        {
            AssetListingId = null,
            ResultId = "external",
            Source = InstrumentOptionSource.External,
            ExternalInstrument = discoveredInstrument
        };
        var incomplete = external with { ResultId = "incomplete", TradingCurrency = "", ExternalInstrument = new() { Ticker = "SPY" } };
        _search.Setup(x => x.SearchAsync("SPY", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([local, external, incomplete]);
        _instrumentImport.Setup(x => x.FindExistingListingAsync(discoveredInstrument, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetListing { Id = 15, Ticker = "SPY", ExchangeMic = "XNAS", TradingCurrency = "USD" });

        var result = await Service().ImportAsync(7, [Row(2), Row(3)], TestContext.Current.CancellationToken);

        Assert.Equal(1, result.ExactMatches);
        Assert.Equal(3, Assert.Single(result.Conflicts).Trade.Row.RowNumber);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task ExternalListingUsesTheTradeWriterThenReusesTheSavedListing()
    {
        var option = new InvestmentInstrumentOptionDto
        {
            ResultId = "discovery-id",
            Ticker = "EXT",
            ExchangeMic = "XNAS",
            TradingCurrency = "USD",
            Source = InstrumentOptionSource.External,
            ExternalInstrument = new()
        };
        _search.Setup(x => x.SearchAsync("EXT", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([option]);
        var ct = TestContext.Current.CancellationToken;

        var result = await Service().ImportAsync(7, [Row(2) with { Instrument = "EXT" }, Row(3) with { Instrument = "EXT" }], ct);

        Assert.Equal(2, result.Imported);
        Assert.Empty(result.Errors);
        _search.Verify(x => x.SearchAsync("EXT", It.IsAny<int>(), ct), Times.Once);
        _writer.Verify(x => x.AddDiscoveredOwnerAsync(It.Is<CreateInvestmentTradeRequest>(r =>
            r.ExternalInstrumentResultId == "discovery-id" && r.AssetListingId == null), 7, option.ExternalInstrument!, ct), Times.Once);
        _writer.Verify(x => x.AddOwnerAsync(It.Is<CreateInvestmentTradeRequest>(r =>
            r.ExternalInstrumentResultId == null && r.AssetListingId == 17), 7, ct), Times.Once);
    }

    [Fact]
    public async Task TotalRowCountMustFitThePlanBeforeInstrumentLookup()
    {
        _plan.Setup(x => x.CanAddMoreEntries(7, 2)).ReturnsAsync(false);

        var result = await Service().ImportAsync(7, [Row(2), Row(3)], TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Failed);
        Assert.Equal(ImportEntryLimitValidator.LimitExceededMessage, Assert.Single(result.Errors));
        Assert.Empty(_search.Invocations);
        Assert.Empty(_writer.Invocations);
    }

    [Fact]
    public async Task TooManyDistinctInstrumentsAreRejectedBeforeInstrumentLookup()
    {
        var rows = Enumerable.Range(2, InvestmentTradeImportService.MaxDistinctInstruments + 1)
            .Select(number => Row(number) with { Instrument = $"SYMBOL{number}" }).ToList();

        var result = await Service().ImportAsync(7, rows, TestContext.Current.CancellationToken);

        Assert.Equal(rows.Count, result.Failed);
        Assert.Contains("distinct instrument identifiers", Assert.Single(result.Errors));
        Assert.Empty(_search.Invocations);
        Assert.Empty(_writer.Invocations);
    }

    [Fact]
    public async Task ExactListingIdsDoNotCountTowardTheDistinctInstrumentCap()
    {
        var rows = Enumerable.Range(2, InvestmentTradeImportService.MaxDistinctInstruments + 1)
            .Select(number => Row(number) with { Instrument = $"listing:{number}" }).ToList();

        var result = await Service().ImportAsync(7, rows, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(result.Errors, error => error.Contains("distinct instrument identifiers"));
        Assert.Empty(_search.Invocations);
    }

    private InvestmentTradeImportService Service() =>
        new(_search.Object, _instrumentImport.Object, Mock.Of<IAssetListingRepository>(), _trades.Object,
            _writer.Object, new ImportEntryLimitValidator(_plan.Object), NullLogger<InvestmentTradeImportService>.Instance);

    private static InvestmentTradeImportRow Row(int number) =>
        new(number, _date, "SPY", InvestmentTransactionTypeDto.Buy, 2m, 100m, "USD", "XNAS");

    private static InvestmentTransaction Existing() =>
        new() { AssetListingId = 15, TradeDate = _date, UserId = 7, Quantity = 2m, UnitPrice = 100m, Currency = "USD" };

    private static InvestmentInstrumentOptionDto Listing(long id, string mic) =>
        new() { AssetListingId = id, Ticker = "SPY", ExchangeMic = mic, TradingCurrency = "USD" };
}