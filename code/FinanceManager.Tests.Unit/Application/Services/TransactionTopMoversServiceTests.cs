using FinanceManager.Application.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Identity.Entities;
using FinanceManager.Domain.Identity.Repositories;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Shared.Services;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class TransactionTopMoversServiceTests
{
    private const int _userId = 7;
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Currency _eur = new(2, "EUR", "€");
    private readonly Mock<ICashTransactionReader> _cash = new(MockBehavior.Strict);
    private readonly Mock<IBondTransactionReader> _bonds = new(MockBehavior.Strict);
    private readonly Mock<IInvestmentTransactionRepository> _trades = new(MockBehavior.Strict);
    private readonly Mock<IDividendPaymentRepository> _dividends = new(MockBehavior.Strict);
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ICurrencyRepository> _currencies = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new(MockBehavior.Strict);
    private readonly Mock<IDateTimeProvider> _clock = new();

    public TransactionTopMoversServiceTests()
    {
        _clock.SetupGet(c => c.UtcNow).Returns(_end.AddDays(1));
        _users.Setup(r => r.GetUser(_userId)).ReturnsAsync(new User { UserId = _userId, Login = "owner", CreationDate = _start, PreferredCurrencyId = DefaultCurrency.PLN.Id });
        _currencies.Setup(r => r.GetCurrency(DefaultCurrency.PLN.Id, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.PLN);
        _currencies.Setup(r => r.GetCurrency(DefaultCurrency.USD.Id, It.IsAny<CancellationToken>())).ReturnsAsync(DefaultCurrency.USD);
        _currencies.Setup(r => r.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(() => new[] { DefaultCurrency.PLN, DefaultCurrency.USD, _eur }.ToAsyncEnumerable());
        _trades.Setup(r => r.GetRangeTotalsByUser(_userId, It.IsAny<OwnerHistoryQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    private TransactionTopMoversService Service =>
        new(_cash.Object, _bonds.Object, _trades.Object, _dividends.Object, _users.Object, _currencies.Object, _exchange.Object, _clock.Object);

    [Fact]
    public async Task RanksMixedCurrenciesAndKinds_ByValueInTheSettingsCurrency_ButKeepsNativeAmounts()
    {
        var ct = TestContext.Current.CancellationToken;
        _cash.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct)).ReturnsAsync(
        [
            new(1, _start.AddDays(1), "PLN", 100m, 100m, "Salary", "Core"),
            new(2, _start.AddDays(2), "usd", 50m, 50m, "Transfer", null),
            new(3, _start.AddDays(3), "PLN", -90m, -90m, "Rent", "Home"),
        ]);
        // 3 units of a bond worth 100 PLN each: 300 PLN, the largest inflow although its amount is the smallest number.
        _bonds.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([new(4, _start.AddDays(4), "PLN", 3m, 300m, "EDO1235", null)]);
        _trades.Setup(r => r.GetTopMoversByUser(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([new(5, _start.AddDays(5), "USD", -25m, -25m, "CSPX", "Buy")]);
        _dividends.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([new(6, _start.AddDays(6), "EUR", 10m, 10m, "iShares Core S&P 500", null)]);
        Rate(DefaultCurrency.USD, [(_end.Date, 4m)]);
        Rate(_eur, [(_end.Date, 4.3m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(_start, _end), ct);

        Assert.Equal("PLN", movers.Currency);
        Assert.Equal(
        [
            new(TransactionKind.Bond, 4, _start.AddDays(4), "EDO1235", null, 3m, null),
            new(TransactionKind.Cash, 2, _start.AddDays(2), "Transfer", null, 50m, "USD"),
            new(TransactionKind.Cash, 1, _start.AddDays(1), "Salary", "Core", 100m, "PLN"),
            new(TransactionKind.Dividend, 6, _start.AddDays(6), "iShares Core S&P 500", null, 10m, "EUR"),
        ], movers.Inflows);
        // -25 USD is -100 PLN, a bigger outflow than the -90 PLN rent.
        Assert.Equal([5L, 3L], movers.Outflows.Select(m => m.EntryId));
        Assert.Empty(movers.UnrankedCurrencies);
    }

    [Fact]
    public async Task ListsAtMostFiveEachWay_TheLargestFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        OnlyCash(ct, [.. Enumerable.Range(1, 5).Select(i => Mover(i, "PLN", i * 10m)), .. Enumerable.Range(6, 5).Select(i => Mover(i, "PLN", -i))]);
        _bonds.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(20, "PLN", 1m, value: 25m), Mover(21, "PLN", -1m, value: -100m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Cash, TransactionKind.Bond]), ct);

        Assert.Equal([5L, 4L, 3L, 20L, 2L], movers.Inflows.Select(m => m.EntryId));
        Assert.Equal([21L, 10L, 9L, 8L, 7L], movers.Outflows.Select(m => m.EntryId));
    }

    [Fact]
    public async Task ConvertsAtTheLatestRateInTheSevenDaysBeforeTheRangeEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        OnlyCash(ct, [Mover(1, "USD", 10m), Mover(2, "PLN", 45m)]);
        // Today's rate is not published yet, so the latest earlier rate (5) applies: 10 USD = 50 PLN, more than 45 PLN.
        Rate(DefaultCurrency.USD, [(_end.Date.AddDays(-3), 3m), (_end.Date.AddDays(-1), 5m), (_end.Date, null)]);

        var movers = await Service.GetTopMovers(_userId, CashOnly, ct);

        Assert.Equal([1L, 2L], movers.Inflows.Select(m => m.EntryId));
        _exchange.Verify(e => e.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"), It.Is<Currency>(c => c.ShortName == "PLN"),
            _end.AddDays(-TransactionTopMoversService.RateLookBackDays), _end, ct), Times.Once);
    }

    [Fact]
    public async Task LeavesOutACurrencyWithoutARate_AndNamesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        OnlyCash(ct, [Mover(1, "USD", 10m), Mover(2, "PLN", 5m), Mover(3, "EUR", -7m), Mover(4, "USD", -3m)]);
        Rate(DefaultCurrency.USD, [(_end.Date.AddDays(-1), null), (_end.Date, null)]);
        Rate(_eur, []);

        var movers = await Service.GetTopMovers(_userId, CashOnly, ct);

        Assert.Equal([2L], movers.Inflows.Select(m => m.EntryId));
        Assert.Empty(movers.Outflows);
        Assert.Equal(["EUR", "USD"], movers.UnrankedCurrencies);
    }

    [Fact]
    public async Task RanksAMinorQuoteUnit_AtAHundredthOfItsMajorRate_KeepingTheNativeAmount()
    {
        var ct = TestContext.Current.CancellationToken;
        var gbp = new Currency(3, "GBP", "£");
        _currencies.Setup(r => r.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(() => new[] { DefaultCurrency.PLN, DefaultCurrency.USD, gbp }.ToAsyncEnumerable());
        _cash.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(1, "PLN", -400m), Mover(2, "GBP", -50m)]);
        // 10,000 GBX = 100 GBP = 500 PLN: a bigger outflow than 400 PLN, though 50 GBP (250 PLN) is not.
        _trades.Setup(r => r.GetTopMoversByUser(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(3, "GBX", -10000m)]);
        Rate(gbp, [(_end.Date, 5m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Cash, TransactionKind.Investment]), ct);

        Assert.Equal([3L, 1L, 2L], movers.Outflows.Select(m => m.EntryId));
        Assert.Equal(("GBX", -10000m), (movers.Outflows[0].Currency, movers.Outflows[0].Amount));
        Assert.Empty(movers.UnrankedCurrencies);
        // GBX and GBP share one lookup of the GBP rate.
        _exchange.Verify(e => e.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), ct), Times.Once);
    }

    [Fact]
    public async Task RanksInAPreferredMinorUnit_ThroughItsMajorCurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        var gbx = new Currency(98, "GBX", "British pence");
        var gbp = new Currency(3, "GBP", "£");
        _users.Setup(r => r.GetUser(_userId)).ReturnsAsync(new User { UserId = _userId, Login = "owner", CreationDate = _start, PreferredCurrencyId = gbx.Id });
        _currencies.Setup(r => r.GetCurrency(gbx.Id, ct)).ReturnsAsync(gbx);
        _currencies.Setup(r => r.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(() => new[] { DefaultCurrency.PLN, DefaultCurrency.USD, _eur, gbp, gbx }.ToAsyncEnumerable());
        _cash.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(3, "GBP", -150m)]);
        _trades.Setup(r => r.GetTopMoversByUser(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(1, "GBX", -10000m), Mover(2, "EUR", -25m)]);
        // No quote is published in pence: EUR is priced in GBP and scaled, and GBP 1 is GBX 100 without any quote.
        _exchange.Setup(e => e.GetExchangeRateAsync(_eur, gbp, It.IsAny<DateTime>(), It.IsAny<DateTime>(), ct))
            .ReturnsAsync([(_end, (decimal?)0.85m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Cash, TransactionKind.Investment]), ct);

        Assert.Equal("GBX", movers.Currency);
        // 150 GBP = 15,000 GBX, then 10,000 GBX, then 25 EUR = 21.25 GBP = 2,125 GBX.
        Assert.Equal([3L, 1L, 2L], movers.Outflows.Select(m => m.EntryId));
        Assert.Equal(("GBP", -150m), (movers.Outflows[0].Currency, movers.Outflows[0].Amount));
        Assert.Equal(("GBX", -10000m), (movers.Outflows[1].Currency, movers.Outflows[1].Amount));
        Assert.Empty(movers.UnrankedCurrencies);
        _exchange.Verify(e => e.GetExchangeRateAsync(_eur, gbp, It.IsAny<DateTime>(), It.IsAny<DateTime>(), ct), Times.Once);
        _exchange.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ARangeEndingInTheFuture_LooksForRatesUpToNow()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = _end.AddDays(1);
        OnlyCash(ct, [Mover(1, "USD", 10m)]);
        Rate(DefaultCurrency.USD, [(now.Date, 4m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(_start, _end.AddMonths(1), Kinds: [TransactionKind.Cash]), ct);

        Assert.Equal([1L], movers.Inflows.Select(m => m.EntryId));
        _exchange.Verify(e => e.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(),
            now.AddDays(-TransactionTopMoversService.RateLookBackDays), now, ct), Times.Once);
    }

    [Fact]
    public async Task ARangeEndingInTheFirstWeekOfYearOne_LooksForRatesFromItsStart()
    {
        var ct = TestContext.Current.CancellationToken;
        var end = new DateTime(1, 1, 3, 0, 0, 0, DateTimeKind.Utc);
        OnlyCash(ct, [Mover(1, "USD", 10m)]);
        Rate(DefaultCurrency.USD, [(end, 4m)]);

        var movers = await Service.GetTopMovers(_userId, new TransactionLogQuery(DateTime.MinValue, end, Kinds: [TransactionKind.Cash]), ct);

        Assert.Equal([1L], movers.Inflows.Select(m => m.EntryId));
        _exchange.Verify(e => e.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), DateTime.MinValue, end, ct), Times.Once);
    }

    [Fact]
    public async Task CountsTheTradesLeftOutForHavingNoPrice()
    {
        var ct = TestContext.Current.CancellationToken;
        var query = new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Investment]);
        _trades.Setup(r => r.GetTopMoversByUser(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([new(1, _start.AddDays(1), "PLN", -1002m, -1002m, "CSPX", "Buy")]);
        _trades.Setup(r => r.GetRangeTotalsByUser(_userId, TransactionLogService.BuildHistoryQuery(query), ct))
            .ReturnsAsync([new("PLN", -1004m, 2, 1), new("USD", -2m, 2, 2)]);

        var movers = await Service.GetTopMovers(_userId, query, ct);

        Assert.Equal([1L], movers.Outflows.Select(m => m.EntryId));
        Assert.Equal(3, movers.UnpricedTrades);
    }

    [Fact]
    public async Task RanksInTheOwnersSettingsCurrency_ConvertingEachCurrencyOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        _users.Setup(r => r.GetUser(_userId)).ReturnsAsync(new User { UserId = _userId, Login = "owner", CreationDate = _start, PreferredCurrencyId = DefaultCurrency.USD.Id });
        _cash.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(1, "PLN", 100m), Mover(2, "USD", 30m)]);
        _trades.Setup(r => r.GetTopMoversByUser(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .ReturnsAsync([Mover(3, "PLN", -40m)]);
        _exchange.Setup(e => e.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "PLN"), It.Is<Currency>(c => c.ShortName == "USD"),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), ct))
            .ReturnsAsync([(_end.Date, (decimal?)0.25m)]);

        var movers = await Service.GetTopMovers(_userId,
            new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Cash, TransactionKind.Investment]), ct);

        Assert.Equal("USD", movers.Currency);
        // 100 PLN is 25 USD, less than the 30 USD transfer.
        Assert.Equal([2L, 1L], movers.Inflows.Select(m => m.EntryId));
        Assert.Equal([3L], movers.Outflows.Select(m => m.EntryId));
        _exchange.Verify(e => e.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), ct), Times.Once);
    }

    [Fact]
    public async Task PassesTheFeedsFiltersToEveryReader_AndSkipsUnselectedKinds()
    {
        var ct = TestContext.Current.CancellationToken;
        var query = new TransactionLogQuery(_start, _end, PageSize: 10, new TransactionLogCursor(_end, TransactionKind.Cash, 3),
            Kinds: [TransactionKind.Dividend], Currencies: ["USD"], Search: "s&p", Direction: TransactionFlow.In, Labels: ["Core"]);
        OwnerHistoryQuery? passed = null;
        _dividends.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct))
            .Callback<int, OwnerHistoryQuery, int, CancellationToken>((_, q, _, _) => passed = q).ReturnsAsync([]);

        var movers = await Service.GetTopMovers(_userId, query, ct);

        Assert.Equal(TransactionLogService.BuildHistoryQuery(query), passed);
        Assert.Null(passed!.Boundary);
        Assert.Empty(movers.Inflows);
        Assert.Empty(movers.Outflows);
        Assert.Empty(movers.UnrankedCurrencies);
    }

    [Fact]
    public async Task RejectsAReversedRange()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetTopMovers(_userId, new TransactionLogQuery(_end, _start), TestContext.Current.CancellationToken));
    }

    private static TransactionLogQuery CashOnly => new(_start, _end, Kinds: [TransactionKind.Cash]);

    private static OwnerMover Mover(long id, string currency, decimal amount, decimal? value = null) =>
        new(id, _start.AddDays(id), currency, amount, value ?? amount, $"Entry {id}", null);

    private void OnlyCash(CancellationToken ct, List<OwnerMover> movers) =>
        _cash.Setup(r => r.GetTopMovers(_userId, It.IsAny<OwnerHistoryQuery>(), TransactionTopMoversService.Take, ct)).ReturnsAsync(movers);

    private void Rate(Currency from, List<(DateTime Date, decimal? Value)> days) =>
        _exchange.Setup(e => e.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == from.ShortName), It.Is<Currency>(c => c.ShortName == "PLN"),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(days);
}