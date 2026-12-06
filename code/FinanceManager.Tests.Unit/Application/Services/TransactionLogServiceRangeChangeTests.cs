using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class TransactionLogServiceRangeChangeTests
{
    private const int _userId = 7;
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICashTransactionReader> _cash = new(MockBehavior.Strict);
    private readonly Mock<IBondTransactionReader> _bonds = new(MockBehavior.Strict);
    private readonly Mock<IInvestmentTransactionRepository> _trades = new(MockBehavior.Strict);

    private readonly Mock<IDividendPaymentRepository> _dividends = new(MockBehavior.Strict);

    private TransactionLogService Service => new(_cash.Object, _bonds.Object, _trades.Object, _dividends.Object);

    [Fact]
    public async Task ReturnsCashPerCurrency_BondsAsOneUnitsLine_TradesAndDividendsPerCurrency_InThatOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var sequence = new MockSequence();
        _cash.InSequence(sequence).Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new("USD", -85m, 1), new("PLN", -477m, 195)]);
        _bonds.InSequence(sequence).Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new("PLN", 6m, 2), new("EUR", 3m, 1)]);
        _trades.InSequence(sequence).Setup(r => r.GetRangeTotalsByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new("USD", -1383.13m, 4, UnpricedCount: 1), new("EUR", 120m, 1)]);
        _dividends.InSequence(sequence).Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new("USD", 12.345678m, 2), new("EUR", 7m, 1)]);

        var lines = await Service.GetRangeChange(_userId, new TransactionLogQuery(_start, _end), ct);

        Assert.Equal(
        [
            new(TransactionKind.Cash, "PLN", -477m, 195),
            new(TransactionKind.Cash, "USD", -85m, 1),
            // Units are units whatever the bond's currency.
            new(TransactionKind.Bond, null, 9m, 3),
            new(TransactionKind.Investment, "EUR", 120m, 1),
            new(TransactionKind.Investment, "USD", -1383.13m, 4, UnpricedCount: 1),
            new(TransactionKind.Dividend, "EUR", 7m, 1),
            new(TransactionKind.Dividend, "USD", 12.345678m, 2),
        ], lines);
    }

    [Fact]
    public async Task GetRangeChange_AndGetItemsPage_PassTheSameFilterFieldsToEveryReader()
    {
        var ct = TestContext.Current.CancellationToken;
        var unspecifiedStart = DateTime.SpecifyKind(_start, DateTimeKind.Unspecified);
        var query = new TransactionLogQuery(unspecifiedStart, _end, PageSize: 10, Currencies: ["PLN", "USD"], Search: "s&p", Direction: TransactionFlow.Out, Labels: ["Groceries", "Rent"]);
        Dictionary<string, OwnerHistoryQuery> historyQueries = [];
        Dictionary<string, OwnerHistoryQuery> rangeQueries = [];

        _cash.Setup(r => r.GetHistory(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => historyQueries["cash"] = q).ReturnsAsync([]);
        _bonds.Setup(r => r.GetHistory(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => historyQueries["bonds"] = q).ReturnsAsync([]);
        _trades.Setup(r => r.GetHistoryByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<long, OwnerHistoryQuery, CancellationToken>((_, q, _) => historyQueries["trades"] = q).ReturnsAsync([]);
        _dividends.Setup(r => r.GetHistory(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => historyQueries["dividends"] = q).ReturnsAsync([]);

        _cash.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => rangeQueries["cash"] = q).ReturnsAsync([]);
        _bonds.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => rangeQueries["bonds"] = q).ReturnsAsync([]);
        _trades.Setup(r => r.GetRangeTotalsByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<long, OwnerHistoryQuery, CancellationToken>((_, q, _) => rangeQueries["trades"] = q).ReturnsAsync([]);
        _dividends.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => rangeQueries["dividends"] = q).ReturnsAsync([]);

        await Service.GetItemsPage(_userId, query, ct);
        await Service.GetRangeChange(_userId, query, ct);

        foreach (var stream in new[] { "cash", "bonds", "trades", "dividends" })
        {
            var expected = historyQueries[stream] with { Take = 0, Boundary = null, IncludeDetails = false };
            Assert.Equal(expected, rangeQueries[stream]);
            Assert.Equal(TransactionFlow.Out, rangeQueries[stream].Direction);
            Assert.Equal(["Groceries", "Rent"], rangeQueries[stream].Labels);
        }
    }

    [Fact]
    public async Task PassesTheRangeCurrenciesAndSearch_ToEveryReader_AsUtc()
    {
        var ct = TestContext.Current.CancellationToken;
        OwnerHistoryQuery? seen = null;
        _cash.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, query, _) => seen = query).ReturnsAsync([]);
        _bonds.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _trades.Setup(r => r.GetRangeTotalsByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _dividends.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        var unspecifiedStart = DateTime.SpecifyKind(_start, DateTimeKind.Unspecified);

        var lines = await Service.GetRangeChange(_userId, new TransactionLogQuery(unspecifiedStart, _end, Currencies: ["PLN"], Search: "rent"), ct);

        Assert.Empty(lines);
        Assert.NotNull(seen);
        Assert.Equal(_start, seen.Start);
        Assert.Equal(DateTimeKind.Utc, seen.Start!.Value.Kind);
        Assert.Equal(_end, seen.End);
        Assert.Equal(["PLN"], seen.Currencies!);
        Assert.Equal("rent", seen.Search);
        Assert.Null(seen.Boundary);
        _dividends.Verify(r => r.GetRangeTotals(_userId, seen, ct), Times.Once);
    }

    [Fact]
    public async Task ReadsOnlyTheSelectedKinds()
    {
        var ct = TestContext.Current.CancellationToken;
        _bonds.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new(null, -2m, 1)]);

        var lines = await Service.GetRangeChange(_userId, new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Bond]), ct);

        Assert.Equal([new TransactionRangeChange(TransactionKind.Bond, null, -2m, 1)], lines);
        _cash.VerifyNoOtherCalls();
        _trades.VerifyNoOtherCalls();
        _dividends.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReadsOnlyDividendsWhenSelected()
    {
        var ct = TestContext.Current.CancellationToken;
        _dividends.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new("USD", 12.345678m, 2)]);

        var lines = await Service.GetRangeChange(_userId, new(_start, _end, Kinds: [TransactionKind.Dividend]), ct);

        Assert.Equal([new TransactionRangeChange(TransactionKind.Dividend, "USD", 12.345678m, 2)], lines);
        _cash.VerifyNoOtherCalls();
        _bonds.VerifyNoOtherCalls();
        _trades.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SkipsEmptyTotals()
    {
        var ct = TestContext.Current.CancellationToken;
        _cash.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new("PLN", 0m, 0)]);
        _bonds.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _trades.Setup(r => r.GetRangeTotalsByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);

        _dividends.Setup(r => r.GetRangeTotals(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);

        Assert.Empty(await Service.GetRangeChange(_userId, new TransactionLogQuery(_start, _end), ct));
    }

    [Fact]
    public async Task RejectsAnEndBeforeTheStart_AndUserIdZero_WithoutReading()
    {
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetRangeChange(_userId, new TransactionLogQuery(_end, _start), ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.GetRangeChange(0, new TransactionLogQuery(_start, _end), ct));
        _cash.VerifyNoOtherCalls();
        _bonds.VerifyNoOtherCalls();
        _trades.VerifyNoOtherCalls();
        _dividends.VerifyNoOtherCalls();
    }
}