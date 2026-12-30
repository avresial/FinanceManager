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
    private readonly Mock<IAssetListingRepository> _listings = new();
    private readonly List<InvestmentTransaction> _existing = [];
    private readonly List<IReadOnlyList<CreateInvestmentTradeRequest>> _batches = [];
    private readonly List<CreateInvestmentTradeRequest> _saved = [];
    private long _lastTradeId;

    public InvestmentTradeImportServiceTests()
    {
        _search.Setup(x => x.SearchAsync("SPY", It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Listing(15, "XNAS"), Listing(16, "XNYS")]);
        _trades.Setup(x => x.GetByUser(7, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _existing);
        _plan.Setup(x => x.CanAddMoreEntries(7, It.IsAny<int>())).ReturnsAsync(true);
        _writer.Setup(x => x.AddOwnerBatchAsync(It.IsAny<IReadOnlyList<CreateInvestmentTradeRequest>>(), 7, It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<CreateInvestmentTradeRequest> requests, long _, CancellationToken _) =>
            {
                _batches.Add(requests);
                var failures = requests.Select(Failure).ToList();
                _saved.AddRange(requests.Where((_, index) => failures[index] is null));
                return Task.FromResult<IReadOnlyList<Exception?>>(failures);
            });
        _writer.Setup(x => x.AddDiscoveredOwnerAsync(It.IsAny<CreateInvestmentTradeRequest>(), 7,
                It.IsAny<InstrumentDiscoveryResultDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CreateInvestmentTradeRequest row, long user, InstrumentDiscoveryResultDto _, CancellationToken _) =>
            {
                if (Failure(row) is Exception failure) throw failure;
                _saved.Add(row);
                return new InvestmentTransactionDto(1, user, 17, row.Type, row.Quantity,
                    row.UnitPrice, row.Currency, row.TradeDate, row.Fee, row.Notes);
            });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ZeroPriceReplayReviewsOnlyRecoveredOccurrences(int recovered)
    {
        for (var index = 0; index < 2; index++)
        {
            var trade = Existing();
            trade.UnitPrice = index < recovered ? 100m : 0m;
            _existing.Add(trade);
        }

        var result = await Service().ImportAsync(7, [Unpriced(2), Unpriced(3)], TestContext.Current.CancellationToken);

        Assert.Empty(_saved);
        Assert.Equal(2 - recovered, result.ExactMatches);
        Assert.Equal(recovered, result.Conflicts.Count);
        Assert.All(result.Conflicts, conflict => Assert.True(conflict.ExistingOccurrences > 0));
    }

    [Fact]
    public async Task ExactPricedRowsTakePriorityAndEachRemainingTradeCoversOnlyOneOccurrence()
    {
        _existing.AddRange([Existing(), Existing()]);
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Unpriced(2), Unpriced(3), Row(4)], ct);

        Assert.Equal(1, review.ExactMatches);
        Assert.Collection(review.Conflicts,
            possible => Assert.Equal((2, 1), (possible.Trade.Row.RowNumber, possible.ExistingOccurrences)),
            surplus => Assert.Equal((3, 0), (surplus.Trade.Row.RowNumber, surplus.ExistingOccurrences)));
        Assert.Empty(_saved);

        await service.ResolveAsync(7, review, new HashSet<int> { 3 }, ct);
        Assert.Equal(0m, Assert.Single(_saved).UnitPrice);
    }

    [Fact]
    public async Task ManualPriceIsPreservedAndSeparateTradesStillImport()
    {
        var trade = Existing();
        trade.UnitPrice = 123m;
        _existing.Add(trade);
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Unpriced(2)], ct);
        Assert.Single(review.Conflicts);
        await service.ResolveAsync(7, review, new HashSet<int>(), ct);
        Assert.Empty(_saved);
        Assert.Equal(123m, trade.UnitPrice);

        var separate = await service.ImportAsync(7, [Row(3), Unpriced(4) with { Fee = 1m },
            Unpriced(5) with { Quantity = 3m }, Unpriced(6) with { Type = InvestmentTransactionTypeDto.Sell }], ct);
        Assert.Equal(4, separate.Imported);
    }

    [Fact]
    public async Task ResolveCountsNewOccurrencesEvenIfTheirPriceWasRecoveredDuringReview()
    {
        _existing.Add(Existing());
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Row(2), Unpriced(3)], ct);
        Assert.Equal(0, Assert.Single(review.Conflicts).ExistingOccurrences);

        _existing.Add(Existing());
        await service.ResolveAsync(7, review, new HashSet<int> { 3 }, ct);
        Assert.Empty(_saved);
    }

    [Fact]
    public async Task TwoRecoveredTradesLeaveOneNewRowAndDoNotConsumeAnExplicitAddition()
    {
        _existing.AddRange([Existing(), Existing()]);
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        StoreSavedTrades();
        var review = await service.ImportAsync(7, [Unpriced(2), Unpriced(3), Unpriced(4), Row(5) with { UnitPrice = 90m }], ct);
        Assert.Equal([2, 3], review.Conflicts.Select(x => x.Trade.Row.RowNumber));
        Assert.Equal([0m, 90m], _saved.Select(x => x.UnitPrice));

        var result = await service.ResolveAsync(7, review, new HashSet<int> { 2 }, ct);
        Assert.Equal(3, result.Imported);
    }

    [Fact]
    public async Task ResolveReservesNewExactMatchBeforeConsideringUnpricedRows()
    {
        _existing.Add(Existing());
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Row(2), Unpriced(3), Row(4)], ct);
        _existing.Add(Existing());

        await service.ResolveAsync(7, review, new HashSet<int> { 3, 4 }, ct);
        Assert.Equal(0m, Assert.Single(_saved).UnitPrice);
    }

    [Fact]
    public async Task ASavedTradeThatGetsItsPriceDuringReview_DoesNotStandForAnApprovedRow()
    {
        var unpriced = Existing();
        unpriced.UnitPrice = 0m;
        _existing.AddRange([Existing(), unpriced]);
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Row(2), Row(3)], ct);
        Assert.Equal(3, Assert.Single(review.Conflicts).Trade.Row.RowNumber);

        unpriced.UnitPrice = 100m;
        var result = await service.ResolveAsync(7, review, new HashSet<int> { 3 }, ct);

        Assert.Equal((1, 0), (result.Imported, result.SkippedConflicts));
    }

    [Fact]
    public async Task ATradeOfTheSameFileSavedWithoutConfirmation_DoesNotStandForAnApprovedRow()
    {
        _existing.Add(Existing());
        StoreSavedTrades(includeUnconfirmed: true);
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Unpriced(2), Unpriced(3) with { Notes = "unconfirmed" }], ct);
        Assert.True(review.SaveUnconfirmed);
        Assert.Equal(2, Assert.Single(review.Conflicts).Trade.Row.RowNumber);

        var result = await service.ResolveAsync(7, review, new HashSet<int> { 2 }, ct);

        Assert.Equal((1, 0), (result.Imported, result.SkippedConflicts));
    }

    [Fact]
    public async Task ATradeAddedWhileAnotherIsDeleted_StillStandsForAnApprovedRow()
    {
        _existing.Add(Existing());
        var service = Service();
        var ct = TestContext.Current.CancellationToken;
        var review = await service.ImportAsync(7, [Unpriced(2)], ct);

        _existing.Clear();
        _existing.Add(Existing());
        var result = await service.ResolveAsync(7, review, new HashSet<int> { 2 }, ct);

        Assert.Empty(_saved);
        Assert.Equal(1, result.SkippedConflicts);
    }

    [Fact]
    public async Task WhenTheSavedTradesCannotBeReadAgain_TheImportReportsWhatItSavedAndWarns()
    {
        _trades.SetupSequence(x => x.GetByUser(7, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Existing()])
            .ThrowsAsync(new TimeoutException());

        var review = await Service().ImportAsync(7, [Unpriced(2), Unpriced(3)], TestContext.Current.CancellationToken);

        Assert.Equal(1, review.Imported);
        Assert.Contains("a row you approve may be skipped", Assert.Single(review.Errors));
    }

    /// <summary>Makes the trades the import saves show up in later reads, as they do in the database.</summary>
    private void StoreSavedTrades(bool includeUnconfirmed = false) =>
        _writer.Setup(x => x.AddOwnerBatchAsync(It.IsAny<IReadOnlyList<CreateInvestmentTradeRequest>>(), 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<CreateInvestmentTradeRequest> requests, long _, CancellationToken _) =>
            {
                var failures = requests.Select(Failure).ToList();
                foreach (var (request, failure) in requests.Zip(failures))
                {
                    if (failure is not null && !includeUnconfirmed)
                        continue;
                    var trade = Existing();
                    trade.UnitPrice = request.UnitPrice;
                    _existing.Add(trade);
                    if (failure is null)
                        _saved.Add(request);
                }

                return failures;
            });

    private static InvestmentTradeImportRow Unpriced(int number) => Row(number) with { UnitPrice = 0m };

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
        Assert.Single(_saved, x => x.AssetListingId == 16);

        // A second occurrence added after the initial review satisfies the selected duplicate.
        _existing.Add(Existing());
        var completed = await service.ResolveAsync(7, result, new HashSet<int> { 3, 4 }, ct);
        Assert.Equal(3, completed.Imported);
        Assert.Empty(completed.Conflicts);
        Assert.Single(_saved, x => x.AssetListingId == 15 && x.Type == InvestmentTransactionTypeDto.Sell);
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
        Assert.Single(_saved);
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
        var reused = Assert.Single(Assert.Single(_batches));
        Assert.Equal((17L, null), (reused.AssetListingId, reused.ExternalInstrumentResultId));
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

    [Fact]
    public async Task TradesOfManyDaysAndOneInstrumentAreSavedTogether_WithOneSearch()
    {
        var rows = Enumerable.Range(2, 501).Select(number => Row(number) with { TradeDate = _date.AddDays(number) }).ToList();

        var result = await Service().ImportAsync(7, rows, TestContext.Current.CancellationToken);

        Assert.Equal((501, 0), (result.Imported, result.Failed));
        Assert.Equal([500, 1], _batches.Select(x => x.Count));
        Assert.Equal(rows.Select(x => x.TradeDate), _saved.Select(x => x.TradeDate));
        _search.Verify(x => x.SearchAsync("SPY", It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ListingIdsAreReadTogetherOnce_AndErrorsStayInRowOrder()
    {
        _listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>())).ReturnsAsync(
            [new AssetListing { Id = 15, Ticker = "SPY", ExchangeMic = "XNAS", TradingCurrency = "USD" }, new AssetListing { Id = 16, Ticker = "OLD", IsActive = false }]);

        var result = await Service().ImportAsync(7, [Row(2) with { Instrument = "listing:15" }, Row(3) with { Instrument = "listing:16" },
            Row(4) with { Instrument = " LISTING:015 " }, Row(5) with { Instrument = "listing:17" }, Row(6) with { Instrument = "listing:18", Quantity = 0 },
            Row(7) with { Instrument = "listing:15", Currency = "EUR" }, Row(8) with { Instrument = "listing:16" }], TestContext.Current.CancellationToken);

        Assert.Equal((2, 5), (result.Imported, result.Failed));
        const string notFound = "Listing ID is invalid or inactive. Check the listing ID.";
        Assert.Equal([$"CSV row 3 (listing:16): {notFound}", $"CSV row 5 (listing:17): {notFound}",
            "CSV row 6 (listing:18): Enter a positive quantity with up to 10 whole digits and 8 decimal places.",
            "CSV row 7 (listing:15): The listing does not match the trade currency or exchange MIC.", $"CSV row 8 (listing:16): {notFound}"], result.Errors);
        _listings.Verify(x => x.GetByIds(It.Is<IReadOnlyCollection<long>>(ids => ids.SequenceEqual(new[] { 15L, 16L, 17L })), It.IsAny<CancellationToken>()), Times.Once);
        _listings.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WhenListingsCannotBeReadTogether_EachRowReadsItsOwn()
    {
        _listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        _listings.Setup(x => x.Get(15, It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        _listings.Setup(x => x.Get(16, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AssetListing { Id = 16, Ticker = "SPY", ExchangeMic = "XNAS", TradingCurrency = "USD" });

        var result = await Service().ImportAsync(7, [Row(2) with { Instrument = "listing:15" }, Row(3) with { Instrument = "listing:16" }],
            TestContext.Current.CancellationToken);

        Assert.Equal((1, 1), (result.Imported, result.Failed));
        Assert.Equal("CSV row 2 (listing:15): Instrument search failed. Try the CSV again or use a listing ID.", Assert.Single(result.Errors));
    }

    [Fact]
    public async Task FailedTradesAreNamedByTheirOwnRow_AndTheOthersAreCounted()
    {
        var result = await Service().ImportAsync(7,
            [Row(2), Row(3) with { Notes = "refused" }, Row(4), Row(5) with { Notes = "broken" }], TestContext.Current.CancellationToken);

        Assert.Equal((2, 2), (result.Imported, result.Failed));
        Assert.Equal(["CSV row 3 (SPY): refused", "CSV row 5 (SPY): The trade could not be saved. Try importing it again."], result.Errors);
    }

    [Fact]
    public async Task UnconfirmedTradesAreReportedInOneMessageAtTheEnd()
    {
        var many = await Service().ImportAsync(7,
            [Row(2) with { Notes = "unconfirmed" }, Row(3) with { Notes = "refused" }, Row(4) with { Notes = "unconfirmed" }, Row(5)], TestContext.Current.CancellationToken);
        var one = await Service().ImportAsync(7, [Row(2) with { Notes = "unconfirmed" }], TestContext.Current.CancellationToken);
        var refused = await Service().ImportAsync(7, [Row(2) with { Notes = "refused" }], TestContext.Current.CancellationToken);

        Assert.Equal((1, 3), (many.Imported, many.Failed));
        Assert.Equal(["CSV row 3 (SPY): refused", "2 trades between CSV rows 2 and 4 may have been saved, but this could not be confirmed. "
            + "Import the file again to check: trades already saved are not added twice."], many.Errors);
        Assert.Equal("CSV row 2 (SPY): The trade may have been saved, but this could not be confirmed. "
            + "Import the file again to check: trades already saved are not added twice.", Assert.Single(one.Errors));
        Assert.Equal((true, true, false), (many.SaveUnconfirmed, one.SaveUnconfirmed, refused.SaveUnconfirmed));
    }

    [Fact]
    public async Task WhenAWholeBatchThrows_EveryRowOfItIsReported()
    {
        _writer.Setup(x => x.AddOwnerBatchAsync(It.IsAny<IReadOnlyList<CreateInvestmentTradeRequest>>(), 7, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        var result = await Service().ImportAsync(7, [Row(2), Row(3)], TestContext.Current.CancellationToken);

        Assert.Equal((0, 2), (result.Imported, result.Failed));
        Assert.Equal(["CSV row 2 (SPY): The trade could not be saved. Try importing it again.",
            "CSV row 3 (SPY): The trade could not be saved. Try importing it again."], result.Errors);
    }

    [Fact]
    public async Task ANewInstrumentIsSavedInFileOrder_AndIsTriedAgainAfterAFailure()
    {
        _search.Setup(x => x.SearchAsync("EXT", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([new InvestmentInstrumentOptionDto
        {
            ResultId = "discovery-id",
            Ticker = "EXT",
            ExchangeMic = "XNAS",
            TradingCurrency = "USD",
            Source = InstrumentOptionSource.External,
            ExternalInstrument = new()
        }]);
        InvestmentTradeImportRow Ext(int number, string? notes = null) => Row(number) with { Instrument = "EXT", Notes = notes ?? $"{number}" };

        var result = await Service().ImportAsync(7,
            [Row(2) with { Notes = "2" }, Ext(3, "refused"), Row(4) with { Notes = "4", TradeDate = _date.AddDays(1) }, Ext(5), Ext(6)],
            TestContext.Current.CancellationToken);

        Assert.Equal((4, 1), (result.Imported, result.Failed));
        Assert.Equal("CSV row 3 (EXT): refused", Assert.Single(result.Errors));
        // Trades of one listing and day are grouped before saving, so row 4 comes after the other instrument's group.
        Assert.Equal(["2", "5", "6", "4"], _saved.Select(x => x.Notes));
    }

    [Fact]
    public async Task CancellingBetweenBatches_StopsTheImport()
    {
        using var cancellation = new CancellationTokenSource();
        _writer.Setup(x => x.AddOwnerBatchAsync(It.IsAny<IReadOnlyList<CreateInvestmentTradeRequest>>(), 7, It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<CreateInvestmentTradeRequest> requests, long _, CancellationToken _) =>
            {
                _batches.Add(requests);
                cancellation.Cancel();
                return Task.FromResult<IReadOnlyList<Exception?>>(new Exception?[requests.Count]);
            });

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Service().ImportAsync(7, [.. Enumerable.Range(2, 501).Select(Row)], cancellation.Token));

        Assert.Single(_batches);
    }

    [Fact]
    public async Task ThePlanLimitIsCheckedAgainForTheTradesToSave()
    {
        _plan.SetupSequence(x => x.CanAddMoreEntries(7, 2)).ReturnsAsync(true).ReturnsAsync(false);

        var result = await Service().ImportAsync(7, [Row(2), Row(3)], TestContext.Current.CancellationToken);

        Assert.Equal((0, 2), (result.Imported, result.Failed));
        Assert.Equal(ImportEntryLimitValidator.LimitExceededMessage, Assert.Single(result.Errors));
        Assert.Empty(_writer.Invocations);
    }

    private static Exception? Failure(CreateInvestmentTradeRequest request) => request.Notes switch
    {
        "refused" => new InvestmentTransactionCommandException("transaction_creation_failed", "refused"),
        "unconfirmed" => new InvestmentTransactionCommandException(InvestmentTransactionCommandException.SaveUnconfirmedCode, "unconfirmed"),
        "broken" => new InvalidOperationException("internal detail"),
        _ => null
    };

    private InvestmentTradeImportService Service() =>
        new(_search.Object, _instrumentImport.Object, _listings.Object, _trades.Object,
            _writer.Object, new ImportEntryLimitValidator(_plan.Object), NullLogger<InvestmentTradeImportService>.Instance);

    private static InvestmentTradeImportRow Row(int number) =>
        new(number, _date, "SPY", InvestmentTransactionTypeDto.Buy, 2m, 100m, "USD", "XNAS");

    private InvestmentTransaction Existing() =>
        new(++_lastTradeId) { AssetListingId = 15, TradeDate = _date, UserId = 7, Quantity = 2m, UnitPrice = 100m, Currency = "USD" };

    private static InvestmentInstrumentOptionDto Listing(long id, string mic) =>
        new() { AssetListingId = id, Ticker = "SPY", ExchangeMic = mic, TradingCurrency = "USD" };
}