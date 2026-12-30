using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
using FinanceManager.Domain.Labels.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Dtos;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class TransactionLogServiceTests
{
    private const int _guestId = -7;
    private static readonly DateTime _day = new(2024, 3, 5, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICashTransactionReader> _cash = new(MockBehavior.Strict);
    private readonly Mock<IBondTransactionReader> _bonds = new(MockBehavior.Strict);
    private readonly Mock<IInvestmentTransactionRepository> _trades = new(MockBehavior.Strict);

    private readonly Mock<IDividendPaymentRepository> _dividends = new(MockBehavior.Strict);

    private TransactionLogService Service => new(_cash.Object, _bonds.Object, _trades.Object, _dividends.Object);

    [Fact]
    public async Task HasAny_StopsAtTheFirstSourceWithData()
    {
        var ct = TestContext.Current.CancellationToken;
        _cash.Setup(r => r.HasAnyEntries(_guestId, ct)).ReturnsAsync(false);
        _bonds.Setup(r => r.HasAnyEntries(_guestId, ct)).ReturnsAsync(true);

        Assert.True(await Service.HasAny(_guestId, ct));
        _trades.VerifyNoOtherCalls();
        _dividends.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HasAny_FallsThroughToDividends_WhenTheOwnerOnlyKeepsAPayout()
    {
        var ct = TestContext.Current.CancellationToken;
        _cash.Setup(r => r.HasAnyEntries(_guestId, ct)).ReturnsAsync(false);
        _bonds.Setup(r => r.HasAnyEntries(_guestId, ct)).ReturnsAsync(false);
        _trades.Setup(r => r.HasAnyByUser(_guestId, ct)).ReturnsAsync(false);
        _dividends.Setup(r => r.HasPayments(_guestId, ct)).ReturnsAsync(true);

        Assert.True(await Service.HasAny(_guestId, ct));
    }

    [Fact]
    public async Task HasAny_RejectsUserIdZero_WithoutReading() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.HasAny(0, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Latest_ReadsEveryStreamSequentially_UnfilteredAndOpenToFutureDates()
    {
        var ct = TestContext.Current.CancellationToken;
        var sequence = new MockSequence();
        var future = DateTime.UtcNow.Date.AddYears(1);
        // No bounds in effect and no filters: future-dated entries lead the list.
        var open = new OwnerHistoryQuery(DateTime.MinValue, DateTime.MaxValue, 5);
        _cash.InSequence(sequence).Setup(r => r.GetHistory(_guestId, open, ct))
            .ReturnsAsync([new(9, future, -11m, "", 0, "PLN", "Bakery", []), new(1, _day, -11m, "", 0, "PLN", "Bakery", [])]);
        _bonds.InSequence(sequence).Setup(r => r.GetHistory(_guestId, open, ct))
            .ReturnsAsync([new(1, _day, 2m, "", 1, "PLN", "Treasury", [])]);
        _trades.InSequence(sequence).Setup(r => r.GetHistoryByUser(_guestId, open, ct))
            .ReturnsAsync([new InvestmentTransaction(1) { PostingDate = _day }]);
        _dividends.InSequence(sequence).Setup(r => r.GetHistory(_guestId, open, ct))
            .ReturnsAsync([new DividendPaymentDto(1, 8, "Fund", "DIV", DateOnly.FromDateTime(_day), 4.5m, "USD", null)]);

        var page = await Service.GetItemsPage(_guestId, TransactionLogQuery.Latest(4), ct);

        Assert.Collection(page.Items,
            item => Assert.Equal(9, Assert.IsType<CurrencyTransactionLogItem>(item).Entry.EntryId),
            item => Assert.Equal(1, Assert.IsType<CurrencyTransactionLogItem>(item).Entry.EntryId),
            item => Assert.IsType<BondTransactionLogItem>(item),
            item => Assert.IsType<InvestmentTransactionLogItem>(item));
        Assert.Equal(new(_day, TransactionKind.Investment, 1), page.NextCursor);
    }

    [Fact]
    public async Task MaxIdTieKeepsLaterKindsAndRequestsOneLookahead()
    {
        var ct = TestContext.Current.CancellationToken;
        var cursor = new TransactionLogCursor(_day, TransactionKind.Cash, long.MaxValue);
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == new OwnerHistoryBoundary(_day, long.MaxValue, false)
            && q.Start == _day && q.End == _day && q.Take == 2 && q.IncludeDetails), ct)).ReturnsAsync([]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == new OwnerHistoryBoundary(_day, long.MaxValue, true)
            && q.Currencies!.Contains("PLN") && q.Search == "sale"), ct)).ReturnsAsync([
                new(long.MaxValue, _day, 1, "sale", 1, "PLN", null, []), new(2, _day, 1, "sale", 1, "PLN", null, [])]);
        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), 1, cursor,
            [TransactionKind.Cash, TransactionKind.Bond], ["PLN"], "sale"), ct);
        Assert.Single(page.Items);
        Assert.Equal(new(_day, TransactionKind.Bond, long.MaxValue), page.NextCursor);
        _trades.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task IntradayCursorPreservesEarlierMidnightTradesAndNormalizesUnspecifiedDates()
    {
        var ct = TestContext.Current.CancellationToken;
        var noon = DateTime.SpecifyKind(_day.AddHours(12), DateTimeKind.Unspecified);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.Is<OwnerHistoryQuery>(q =>
            q.Boundary!.Date == noon && q.Boundary.Date.Kind == DateTimeKind.Utc && q.End == noon && q.Take == 26), ct))
            .ReturnsAsync([new InvestmentTransaction(long.MaxValue) { PostingDate = _day }]);
        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), Cursor: new(noon, TransactionKind.Cash, 1),
            Kinds: [TransactionKind.Investment]), ct);
        Assert.IsType<InvestmentTransactionLogItem>(Assert.Single(page.Items));
        Assert.Null(page.NextCursor);
    }

    [Theory]
    [InlineData(TransactionFlow.In)]
    [InlineData(TransactionFlow.Out)]
    public async Task ItemsPage_PassesTheDirectionToEveryReader(TransactionFlow direction)
    {
        var ct = TestContext.Current.CancellationToken;
        // Each reader applies direction before taking rows. The service forwards the filter and merges the rows.
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Direction == direction && q.Take == 3), ct))
            .ReturnsAsync([new(4, _day, direction == TransactionFlow.In ? 5m : -5m, "cash", 0, "PLN", null, [])]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Direction == direction && q.Take == 3), ct))
            .ReturnsAsync([new(3, _day, direction == TransactionFlow.In ? 2m : -2m, "bond", 1, "PLN", null, [])]);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.Is<OwnerHistoryQuery>(q => q.Direction == direction && q.Take == 3), ct))
            .ReturnsAsync([new InvestmentTransaction(2) { PostingDate = _day,
                Type = direction == TransactionFlow.In ? InvestmentTransactionType.Sell : InvestmentTransactionType.Buy }]);

        var payout = new DividendPaymentDto(1, 8, "Fund", "DIV", DateOnly.FromDateTime(_day), 2m, "PLN", null);
        _dividends.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Direction == direction && q.Take == 3), ct))
            .ReturnsAsync(direction == TransactionFlow.In ? [payout] : []);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), 2, Direction: direction), ct);

        Assert.Collection(page.Items,
            item => Assert.Equal(4, Assert.IsType<CurrencyTransactionLogItem>(item).Entry.EntryId),
            item => Assert.Equal(3, Assert.IsType<BondTransactionLogItem>(item).Entry.EntryId));
        Assert.Equal(new(_day, TransactionKind.Bond, 3), page.NextCursor);
        _cash.VerifyAll();
        _bonds.VerifyAll();
        _trades.VerifyAll();
        _dividends.VerifyAll();
    }

    [Fact]
    public async Task GetCurrencies_MergesTheStreamsSortedWithoutQuoteUnits()
    {
        var ct = TestContext.Current.CancellationToken;
        var sequence = new MockSequence();
        _cash.InSequence(sequence).Setup(r => r.GetCurrencies(_guestId, ct)).ReturnsAsync(["usd", "PLN"]);
        _bonds.InSequence(sequence).Setup(r => r.GetCurrencies(_guestId, ct)).ReturnsAsync(["PLN"]);
        _trades.InSequence(sequence).Setup(r => r.GetCurrenciesByUser(_guestId, ct)).ReturnsAsync(["GBX", "ILA", "ZAC", " eur ", "GBP"]);
        _dividends.InSequence(sequence).Setup(r => r.GetCurrencies(_guestId, ct)).ReturnsAsync(["chf", "USD"]);

        Assert.Equal(["CHF", "EUR", "GBP", "PLN", "USD"], await Service.GetCurrencies(_guestId, ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.GetCurrencies(0, ct));
    }

    [Fact]
    public async Task GetLabelNames_MergesTheStreams_TrimmedDistinctIgnoringCaseAndSorted()
    {
        var ct = TestContext.Current.CancellationToken;
        var sequence = new MockSequence();
        _cash.InSequence(sequence).Setup(r => r.GetLabelNames(_guestId, ct)).ReturnsAsync(["Rent", "groceries", " "]);
        _bonds.InSequence(sequence).Setup(r => r.GetLabelNames(_guestId, ct)).ReturnsAsync(["Groceries"]);
        _trades.InSequence(sequence).Setup(r => r.GetLabelNamesByUser(_guestId, ct)).ReturnsAsync([" Long term ", "RENT"]);

        Assert.Equal(["groceries", "Long term", "Rent"], await Service.GetLabelNames(_guestId, ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.GetLabelNames(0, ct));
    }

    [Fact]
    public async Task FilteredCursorWalkReadsEveryPageOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var noon = _day.AddHours(12);
        var query = new TransactionLogQuery(_day, _day.AddDays(1), 2, Kinds: [TransactionKind.Cash], Currencies: ["PLN"], Search: "shop");
        // First page: pageSize + 1 rows are requested with the filters; the extra row only yields the next cursor.
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == null && q.Take == 3 && q.End == _day.AddDays(1)
            && q.Currencies!.Contains("PLN") && q.Search == "shop"), ct))
            .ReturnsAsync([new(5, noon, 1, "shop", 0, "PLN", null, []), new(4, noon, 1, "shop", 0, "PLN", null, []), new(3, _day, 1, "shop", 0, "PLN", null, [])]);
        var first = await Service.GetItemsPage(_guestId, query, ct);
        Assert.Equal([5L, 4L], first.Items.Cast<CurrencyTransactionLogItem>().Select(item => item.Entry.EntryId));
        Assert.Equal(new(noon, TransactionKind.Cash, 4), first.NextCursor);

        // Second page resumes strictly after the cursor row (same kind, so the id is exclusive) and ends the walk.
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == new OwnerHistoryBoundary(noon, 4, false) && q.End == noon && q.Take == 3), ct))
            .ReturnsAsync([new(3, _day, 1, "shop", 0, "PLN", null, [])]);
        var second = await Service.GetItemsPage(_guestId, query with { Cursor = first.NextCursor }, ct);
        Assert.Equal([3L], second.Items.Cast<CurrencyTransactionLogItem>().Select(item => item.Entry.EntryId));
        Assert.Null(second.NextCursor);
        _bonds.VerifyNoOtherCalls();
        _trades.VerifyNoOtherCalls();
        _dividends.VerifyNoOtherCalls();
    }

    // A payment sits at UTC midnight and ranks after every other kind on a tie, so after a trade cursor with the same id
    // only the dividend stream keeps that id, and the next cursor names the dividend.
    [Fact]
    public async Task DividendsJoinTheMerge_AndResumeAfterATradeCursorWithTheSameId()
    {
        var ct = TestContext.Current.CancellationToken;
        var cursor = new TransactionLogCursor(_day, TransactionKind.Investment, 5);
        var exclusive = new OwnerHistoryBoundary(_day, 5, false);
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == exclusive && q.Take == 2), ct)).ReturnsAsync([]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == exclusive), ct)).ReturnsAsync([]);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == exclusive), ct))
            .ReturnsAsync([new InvestmentTransaction(4) { PostingDate = _day, AssetListing = new() { Ticker = "ABC" } }]);
        _dividends.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Boundary == new OwnerHistoryBoundary(_day, 5, true)
            && q.Currencies!.Contains("USD") && q.Search == "div" && q.IncludeDetails), ct))
            .ReturnsAsync([new DividendPaymentDto(5, 8, "Fund", "DIV", DateOnly.FromDateTime(_day), 2m, "USD", "div")]);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), 1, cursor, null, ["USD"], "div"), ct);

        Assert.Equal(5, Assert.IsType<DividendTransactionLogItem>(Assert.Single(page.Items)).Payment.Id);
        Assert.Equal(new(_day, TransactionKind.Dividend, 5), page.NextCursor);
    }

    [Fact]
    public async Task DividendKindFilter_ReadsOnlyThePayments()
    {
        var ct = TestContext.Current.CancellationToken;
        _dividends.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync([new DividendPaymentDto(3, 8, "Fund", "DIV", DateOnly.FromDateTime(_day), 2m, "USD", null)]);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), Kinds: [TransactionKind.Dividend]), ct);

        Assert.IsType<DividendTransactionLogItem>(Assert.Single(page.Items));
        _cash.VerifyNoOtherCalls();
        _bonds.VerifyNoOtherCalls();
        _trades.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LabelFilterIsPassedToEverySelectedReader()
    {
        var ct = TestContext.Current.CancellationToken;
        string[] labels = ["Groceries", "rent"];
        _cash.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Labels == labels && q.Search == "shop"), ct))
            .ReturnsAsync([new(2, _day, -5, "shop", 0, "PLN", null, [new FinancialLabel { Name = "Groceries" }])]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Labels == labels && q.Search == "shop"), ct))
            .ReturnsAsync([]);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.Is<OwnerHistoryQuery>(q => q.Labels == labels && q.Search == "shop"), ct))
            .ReturnsAsync([new InvestmentTransaction(1) { PostingDate = _day }]);
        _dividends.Setup(r => r.GetHistory(_guestId, It.Is<OwnerHistoryQuery>(q => q.Labels == labels && q.Search == "shop"), ct))
            .ReturnsAsync([]);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), Search: "shop", Labels: labels), ct);

        Assert.Equal(2, page.Items.Count);
        Assert.IsType<CurrencyTransactionLogItem>(page.Items[0]);
        Assert.IsType<InvestmentTransactionLogItem>(page.Items[1]);
        _cash.VerifyAll();
        _bonds.VerifyAll();
        _trades.VerifyAll();
        _dividends.VerifyAll();
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData(new string[0], new string[0])]
    [InlineData(new[] { " Groceries ", "groceries", "GROCERIES", "  ", "", "Żywność" }, new[] { "GROCERIES", "ŻYWNOŚĆ" })]
    public void NormalizedLabels_TrimsUpperCasesAndDeduplicates(string[]? labels, string[] expected) =>
        Assert.Equal(expected, new OwnerHistoryQuery(null, null, 1, Labels: labels).NormalizedLabels());

    [Fact]
    public async Task ItemsPage_AttachesLedgerTotalsToThePageRowsOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var query = new TransactionLogQuery(_day, _day.AddDays(1), 2, Kinds: [TransactionKind.Cash, TransactionKind.Bond]) { IncludeRunningTotals = true };
        _cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([
            new(9, _day.AddHours(3), -5, "a", 0, "PLN", null, []), new(8, _day.AddHours(1), -5, "b", 0, "PLN", null, [])]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new(4, _day.AddHours(2), 3, "", 1, "PLN", "EDO", [])]);
        // The lookahead row (cash 8) is cut from the page, so its balance is never read.
        _cash.Setup(r => r.GetBalancesAfter(_guestId, It.Is<IReadOnlyCollection<long>>(ids => ids.SequenceEqual(new[] { 9L })), ct))
            .ReturnsAsync(new Dictionary<long, OwnerRunningTotal> { [9] = new(0, _day.AddHours(3), -5, 120m) });
        _bonds.Setup(r => r.GetPositionsAfter(_guestId, It.Is<IReadOnlyCollection<long>>(ids => ids.SequenceEqual(new[] { 4L })), ct))
            .ReturnsAsync(new Dictionary<long, OwnerRunningTotal> { [4] = new(1, _day.AddHours(2), 3, 18m) });

        var page = await Service.GetItemsPage(_guestId, query, ct);

        Assert.Equal(120m, Assert.IsType<CurrencyTransactionLogItem>(page.Items[0]).BalanceAfter);
        Assert.Equal(18m, Assert.IsType<BondTransactionLogItem>(page.Items[1]).PositionAfter);
        Assert.Equal(new(_day.AddHours(2), TransactionKind.Bond, 4), page.NextCursor);
    }

    [Fact]
    public async Task ItemsPage_ComputesTotalsFromTheWholeLedger_NotFromTheListedRows()
    {
        var ct = TestContext.Current.CancellationToken;
        // Entries 1-3 in PLN (id 1 filtered out of the page by search), 4 in another currency, ties ordered by id.
        var ledger = new InMemoryOwnerLedger().Add(0, _day, 100).Add(0, _day.AddHours(1), -30).Add(0, _day.AddHours(1), 5).Add(1, _day, 1000);
        _bonds.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        // A dividend is outside every balance, so it reads no total and passes through unchanged.
        var payout = new DividendPaymentDto(7, 8, "Fund", "DIV", DateOnly.FromDateTime(_day), 2m, "PLN", "x");
        _dividends.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([payout]);
        var cash = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([
            new(3, _day.AddHours(1), 5, "x", 0, "PLN", null, []), new(2, _day.AddHours(1), -30, "x", 0, "PLN", null, [])]);
        cash.Setup(r => r.GetBalancesAfter(_guestId, It.IsAny<IReadOnlyCollection<long>>(), ct))
            .Returns((int userId, IReadOnlyCollection<long> ids, CancellationToken token) => ledger.GetBalancesAfter(userId, ids, token));

        var page = await new TransactionLogService(cash.Object, _bonds.Object, _trades.Object, _dividends.Object)
            .GetItemsPage(_guestId, new(_day, _day.AddDays(1), Search: "x") { IncludeRunningTotals = true }, ct);

        Assert.Equal([75m, 70m], page.Items.OfType<CurrencyTransactionLogItem>().Select(item => item.BalanceAfter));
        Assert.Equal(payout, Assert.Single(page.Items.OfType<DividendTransactionLogItem>()).Payment);
    }

    // A label filter narrows the listed rows only: the balance after each row still counts every entry of its currency.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ItemsPage_LabelFilterLeavesTotalsOnTheWholeLedger(bool withSearch)
    {
        var ct = TestContext.Current.CancellationToken;
        // Entries 1-3 in PLN (id 1, without the label, filtered out of the page), 4 in another currency, ties ordered by id.
        var ledger = new InMemoryOwnerLedger().Add(0, _day, 100).Add(0, _day.AddHours(1), -30).Add(0, _day.AddHours(1), 5).Add(1, _day, 1000);
        _bonds.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        _dividends.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([]);
        var cash = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([
            new(3, _day.AddHours(1), 5, "x", 0, "PLN", null, []), new(2, _day.AddHours(1), -30, "x", 0, "PLN", null, [])]);
        cash.Setup(r => r.GetBalancesAfter(_guestId, It.IsAny<IReadOnlyCollection<long>>(), ct))
            .Returns((int userId, IReadOnlyCollection<long> ids, CancellationToken token) => ledger.GetBalancesAfter(userId, ids, token));

        var page = await new TransactionLogService(cash.Object, _bonds.Object, _trades.Object, _dividends.Object)
            .GetItemsPage(_guestId, new(_day, _day.AddDays(1), Search: withSearch ? "x" : null, Labels: ["Groceries"]) { IncludeRunningTotals = true }, ct);

        Assert.Equal([75m, 70m], page.Items.Cast<CurrencyTransactionLogItem>().Select(item => item.BalanceAfter));
    }

    [Fact]
    public async Task ItemsPage_WithoutOptingIn_ReadsNoTotals()
    {
        var ct = TestContext.Current.CancellationToken;
        // Strict mocks without total setups: any GetBalancesAfter / GetPositionsAfter call would throw.
        _cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new(9, _day, -5, "a", 0, "PLN", null, [])]);
        _bonds.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new(4, _day, 3, "", 1, "PLN", "EDO", [])]);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), Kinds: [TransactionKind.Cash, TransactionKind.Bond]), ct);

        Assert.Null(page.Items.OfType<CurrencyTransactionLogItem>().Single().BalanceAfter);
        Assert.Null(page.Items.OfType<BondTransactionLogItem>().Single().PositionAfter);
    }

    [Fact]
    public async Task ItemsPage_WithOnlyTrades_ReadsNoTotals()
    {
        var ct = TestContext.Current.CancellationToken;
        _trades.Setup(r => r.GetHistoryByUser(_guestId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([new InvestmentTransaction(1) { PostingDate = _day }]);

        var page = await Service.GetItemsPage(_guestId, new(_day, _day.AddDays(1), Kinds: [TransactionKind.Investment]) { IncludeRunningTotals = true }, ct);

        Assert.IsType<InvestmentTransactionLogItem>(Assert.Single(page.Items));
        _cash.VerifyNoOtherCalls();
        _bonds.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CursorBeforeRangeSkipsAllReaders()
    {
        var page = await Service.GetItemsPage(_guestId, new(_day, _day, Cursor: new(_day.AddTicks(-1), TransactionKind.Cash, 1)), TestContext.Current.CancellationToken);
        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task InvalidLimitsRejected(int count)
    {
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.GetItemsPage(_guestId, new(_day, _day, count), ct));
    }

    [Fact]
    public async Task CancelledAndInvalidQueriesDoNotOpenReaders()
    {
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<OperationCanceledException>(() => Service.GetItemsPage(_guestId, new(_day, _day), new CancellationToken(true)));
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetItemsPage(_guestId, new(_day, _day.AddTicks(-1)), ct));
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetItemsPage(_guestId, new(_day, _day, Cursor: new(_day, TransactionKind.Cash, 0)), ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service.GetItemsPage(0, new(_day, _day), ct));
    }

    [Fact]
    public async Task StreamItems_MergesKindsInOrder_RefillsOnlyNonExhaustedSources_AndEnforcesMaxItems()
    {
        var ct = TestContext.Current.CancellationToken;
        List<CashLogEntry> cashRows = [.. Enumerable.Range(1, 1000).Select(rank =>
            new CashLogEntry(2000 - rank, _day, -1m, $"Cash {rank}", 1, "PLN", null, []))];
        List<BondLogEntry> bondRows = [new(1899, _day, 5m, "Bond", 1, "PLN", "EDO", [])];
        List<int> cashTakes = [];
        List<int> bondTakes = [];

        _cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync((int _, OwnerHistoryQuery q, CancellationToken _) =>
            {
                cashTakes.Add(q.Take);
                var source = cashRows.Where(r => r.PostingDate >= q.Start && r.PostingDate <= q.End);
                if (q.Boundary is OwnerHistoryBoundary b)
                    source = source.Where(r => r.PostingDate < b.Date || r.PostingDate == b.Date && (b.IncludeEqualId ? r.EntryId <= b.EntryId : r.EntryId < b.EntryId));
                return [.. source.OrderByDescending(r => r.PostingDate).ThenByDescending(r => r.EntryId).Take(q.Take)];
            });
        _bonds.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync((int _, OwnerHistoryQuery q, CancellationToken _) =>
            {
                bondTakes.Add(q.Take);
                var source = bondRows.Where(r => r.PostingDate >= q.Start && r.PostingDate <= q.End);
                if (q.Boundary is OwnerHistoryBoundary b)
                    source = source.Where(r => r.PostingDate < b.Date || r.PostingDate == b.Date && (b.IncludeEqualId ? r.EntryId <= b.EntryId : r.EntryId < b.EntryId));
                return [.. source.OrderByDescending(r => r.PostingDate).ThenByDescending(r => r.EntryId).Take(q.Take)];
            });

        List<(TransactionKind Kind, long Id)> streamed = [];
        await foreach (var item in Service.StreamItems(_guestId, new(_day, _day, 100, Kinds: [TransactionKind.Cash, TransactionKind.Bond]), maxItems: 960, ct))
        {
            streamed.Add(item switch
            {
                CurrencyTransactionLogItem c => (TransactionKind.Cash, c.Entry.EntryId),
                BondTransactionLogItem b => (TransactionKind.Bond, b.Entry.EntryId),
                _ => throw new InvalidOperationException()
            });
        }

        Assert.Equal(960, streamed.Count);
        // Tie at EntryId 1899 on the same posting date: cash precedes bond.
        Assert.Equal((TransactionKind.Cash, 1899L), streamed[100]);
        Assert.Equal((TransactionKind.Bond, 1899L), streamed[101]);
        // Initial read of 100, then refill of 850 (MaxBatchSize), then final refill sized to remaining budget (960 - 951 = 9).
        Assert.Equal([100, ITransactionLogService.MaxBatchSize, 9], cashTakes);
        // Bond returned 1 < 100 on the first read and is never queried again.
        Assert.Equal([100], bondTakes);
    }

    [Fact]
    public async Task StreamItems_RejectsInvalidArgumentsAndHonorsCancellationBeforeRefill()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Throws<ArgumentOutOfRangeException>(() => Service.StreamItems(0, new(_day, _day), 10, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => Service.StreamItems(_guestId, new(_day, _day, 0), 10, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => Service.StreamItems(_guestId, new(_day, _day, 101), 10, ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => Service.StreamItems(_guestId, new(_day, _day), 0, ct));
        Assert.Throws<ArgumentException>(() => Service.StreamItems(_guestId, new(_day, _day.AddTicks(-1)), 10, ct));
        Assert.Throws<ArgumentException>(() => Service.StreamItems(_guestId, new(_day, _day) { IncludeRunningTotals = true }, 10, ct));

        using var cts = new CancellationTokenSource();
        _cash.Setup(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new CashLogEntry(2, _day, -1m, "A", 1, "PLN", null, []), new CashLogEntry(1, _day, -1m, "B", 1, "PLN", null, [])]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in Service.StreamItems(_guestId, new(_day, _day, 2, Kinds: [TransactionKind.Cash]), 10, cts.Token))
                cts.Cancel();
        });

        _cash.Verify(r => r.GetHistory(_guestId, It.IsAny<OwnerHistoryQuery>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}