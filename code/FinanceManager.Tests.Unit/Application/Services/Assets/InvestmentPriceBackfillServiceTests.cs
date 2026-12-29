using FinanceManager.Application.Assets.Pricing;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Assets;

[Trait("Category", "Unit")]
public class InvestmentPriceBackfillServiceTests
{
    private static readonly DateTime _start = new(2026, 7, 13);
    private static readonly DateTime _end = new(2026, 7, 24);

    private readonly Mock<IInvestmentTransactionRepository> _transactionRepository = new();
    private readonly Mock<IInvestmentPriceProvider> _priceProvider = new();
    private readonly Mock<IPriceQuoteRepository> _quotes = new();
    private readonly PriceUpdateTurn _turn = new();

    private InvestmentPriceBackfillService CreateSut() => new(
        _transactionRepository.Object,
        _priceProvider.Object,
        _quotes.Object,
        _turn,
        NullLogger<InvestmentPriceBackfillService>.Instance);

    [Fact]
    public async Task Backfill_UsesSameCoverageRulesAndFetchesOnlyUnresolvedListingsInOrder()
    {
        SetListings(10, 20, 30, 40, 50, 60);
        var source = new MarketDataSymbol { Id = 1, AssetListingId = 20, Provider = MarketDataProvider.Eodhd };
        var answered = new MarketDataSymbol
        {
            Id = 2,
            AssetListingId = 10,
            Provider = MarketDataProvider.Eodhd,
            PricesAskedFrom = DateOnly.FromDateTime(_start),
            PricesAskedAt = DateTimeOffset.UtcNow
        };
        PriceQuote[] stored =
        [
            Quote(10, _start, answered), Quote(10, _end, answered),
            Quote(20, _start, source), Quote(20, _end, source),
            Quote(30, _start, source), Quote(30, _end, source),
            Quote(40, _start),
            Quote(60, _start), Quote(60, _end),
        ];
        _quotes.Setup(x => x.GetRangeBestFirstWithSources(It.IsAny<IReadOnlyCollection<long>>(),
                PriceQuoteCoverage.DayStart(_start), PriceQuoteCoverage.DayEnd(_end), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, DateTimeOffset _, DateTimeOffset _, CancellationToken _) =>
            {
                Assert.True(_turn.IsTaken);
                return stored.Where(x => ids.Contains(x.AssetListingId)).ToArray();
            });
        List<long> fetched = [];
        _priceProvider
            .Setup(x => x.EnsureQuotesAsync(It.IsAny<long>(), _start, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync((long id, DateTime _, DateTime _, CancellationToken _) =>
            {
                Assert.True(_turn.IsTaken);
                fetched.Add(id);
                return id != 50;
            });

        var result = await CreateSut().BackfillAsync(_start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(6, 5, 1), result);
        Assert.Equal([20L, 40L, 50L], fetched);
    }

    [Fact]
    public async Task Backfill_RechecksPreviouslyCoveredListingsAfterAnEarlierFetch()
    {
        SetListings(10, 20, 30);
        var source = new MarketDataSymbol { Id = 1, AssetListingId = 30, Provider = MarketDataProvider.Eodhd, IsEnabled = false };
        PriceQuote[] stored = [Quote(20, _start), Quote(20, _end), Quote(30, _start, source), Quote(30, _end, source)];
        _quotes.Setup(x => x.GetRangeBestFirstWithSources(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<DateTimeOffset>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> ids, DateTimeOffset _, DateTimeOffset _, CancellationToken _) =>
                stored.Where(x => ids.Contains(x.AssetListingId)).ToArray());
        _priceProvider
            .Setup(x => x.EnsureQuotesAsync(10L, _start, _end, It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                stored = stored.Where(x => x.AssetListingId != 20).ToArray();
                source.IsEnabled = true;
            })
            .ReturnsAsync(true);

        var result = await CreateSut().BackfillAsync(_start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(3, 1, 2), result);
        _priceProvider.Verify(x => x.EnsureQuotesAsync(20L, _start, _end, It.IsAny<CancellationToken>()), Times.Once);
        _priceProvider.Verify(x => x.EnsureQuotesAsync(30L, _start, _end, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Backfill_ManualPriceCanCoverAGapBetweenMultipleAutomaticSources(bool hasManualPrice)
    {
        SetListings(10);
        var end = _start.AddDays(2);
        var first = new MarketDataSymbol { Id = 1, AssetListingId = 10, Provider = MarketDataProvider.Eodhd };
        var second = new MarketDataSymbol { Id = 2, AssetListingId = 10, Provider = MarketDataProvider.TwelveData };
        List<PriceQuote> stored = [Quote(10, _start, first), Quote(10, _start, second), Quote(10, end, first), Quote(10, end, second)];
        if (hasManualPrice) stored.Add(Quote(10, _start.AddDays(1)));
        _quotes.Setup(x => x.GetRangeBestFirstWithSources(It.IsAny<IReadOnlyCollection<long>>(),
                PriceQuoteCoverage.DayStart(_start), PriceQuoteCoverage.DayEnd(end), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);
        _priceProvider.Setup(x => x.EnsureQuotesAsync(10, _start, end, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await CreateSut().BackfillAsync(_start, end, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(1, 1, 0), result);
        _priceProvider.Verify(x => x.EnsureQuotesAsync(10, _start, end, It.IsAny<CancellationToken>()), hasManualPrice ? Times.Never() : Times.Once());
    }

    [Theory]
    [InlineData(12, 100)]
    [InlineData(400, 40)]
    public async Task Backfill_BoundsEachReadByListingCountAndWindowLength(int days, int firstBatchSize)
    {
        var ids = Enumerable.Range(1, firstBatchSize + 1).Select(id => (long)id).ToArray();
        SetListings(ids);
        var end = _start.AddDays(days - 1);
        List<long[]> batches = [];
        _quotes.Setup(x => x.GetRangeBestFirstWithSources(It.IsAny<IReadOnlyCollection<long>>(),
                PriceQuoteCoverage.DayStart(_start), PriceQuoteCoverage.DayEnd(end), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<long> batch, DateTimeOffset _, DateTimeOffset _, CancellationToken _) =>
            {
                batches.Add([.. batch]);
                return batch.SelectMany(id => new[] { Quote(id, _start), Quote(id, end) }).ToArray();
            });

        var result = await CreateSut().BackfillAsync(_start, end, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(ids.Length, ids.Length, 0), result);
        Assert.Collection(batches, batch => Assert.Equal(ids[..firstBatchSize], batch), batch => Assert.Equal([ids[^1]], batch));
        _priceProvider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Backfill_PreservesWeekendLookup()
    {
        SetListings(10);
        var saturday = _start.AddDays(5);
        var sunday = saturday.AddDays(1);
        _priceProvider.Setup(x => x.EnsureQuotesAsync(10, saturday, sunday, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await CreateSut().BackfillAsync(saturday, sunday, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(1, 1, 0), result);
        _quotes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Backfill_ReleasesTheTurnWhenTheReadIsCancelled()
    {
        SetListings(10);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        _quotes.Setup(x => x.GetRangeBestFirstWithSources(It.IsAny<IReadOnlyCollection<long>>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), cancel.Token))
            .Returns(() =>
            {
                Assert.True(_turn.IsTaken);
                cancel.Cancel();
                return Task.FromCanceled<IReadOnlyList<PriceQuote>>(cancel.Token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateSut().BackfillAsync(_start, _end, cancel.Token));

        _priceProvider.VerifyNoOtherCalls();
        Assert.False(_turn.IsTaken);
    }

    [Fact]
    public async Task Backfill_WithNoHeldListings_DoesNotTouchPriceProvider()
    {
        SetListings();

        var result = await CreateSut().BackfillAsync(_start, _end, TestContext.Current.CancellationToken);

        Assert.Equal(new InvestmentPriceBackfillResult(0, 0, 0), result);
        _quotes.VerifyNoOtherCalls();
        _priceProvider.VerifyNoOtherCalls();
    }

    private void SetListings(params long[] ids) => _transactionRepository
        .Setup(x => x.GetDistinctAssetListingIds(It.IsAny<CancellationToken>())).ReturnsAsync(ids);

    private static PriceQuote Quote(long id, DateTime day, MarketDataSymbol? source = null) => new()
    {
        AssetListingId = id,
        PriceTime = PriceQuoteCoverage.DayStart(day),
        Provider = source?.Provider ?? MarketDataProvider.Manual,
        QuoteType = source is null ? PriceQuoteType.Manual : PriceQuoteType.EndOfDay,
        MarketDataSymbolId = source?.Id,
        MarketDataSymbol = source
    };
}