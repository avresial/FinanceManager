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
public class TransactionLogServiceDaysTests
{
    private const int _userId = 7;
    private static readonly DateTime _start = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly _first = new(2026, 9, 6);
    private readonly Mock<ICashTransactionReader> _cash = new(MockBehavior.Strict);
    private readonly Mock<IBondTransactionReader> _bonds = new(MockBehavior.Strict);
    private readonly Mock<IInvestmentTransactionRepository> _trades = new(MockBehavior.Strict);
    private readonly Mock<IDividendPaymentRepository> _dividends = new(MockBehavior.Strict);

    private TransactionLogService Service => new(_cash.Object, _bonds.Object, _trades.Object, _dividends.Object);

    [Fact]
    public async Task MergesTheDaysOfEveryKind_OnceEach_Ascending()
    {
        var ct = TestContext.Current.CancellationToken;
        _cash.Setup(r => r.GetDays(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([_first.AddDays(9), _first]);
        _bonds.Setup(r => r.GetDays(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([_first]);
        _trades.Setup(r => r.GetDaysByUser(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([_first.AddDays(3)]);
        _dividends.Setup(r => r.GetDays(_userId, It.IsAny<OwnerHistoryQuery>(), ct)).ReturnsAsync([_first.AddDays(9), _first.AddDays(1)]);

        var days = await Service.GetDays(_userId, new TransactionLogQuery(_start, _end), ct);

        Assert.Equal([_first, _first.AddDays(1), _first.AddDays(3), _first.AddDays(9)], days);
    }

    [Fact]
    public async Task ReadsOnlyTheSelectedKinds_WithTheQuerysFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        OwnerHistoryQuery? sent = null;
        _bonds.Setup(r => r.GetDays(_userId, It.IsAny<OwnerHistoryQuery>(), ct))
            .Callback<int, OwnerHistoryQuery, CancellationToken>((_, q, _) => sent = q).ReturnsAsync([_first]);

        var days = await Service.GetDays(_userId, new TransactionLogQuery(_start, _end, Kinds: [TransactionKind.Bond], Currencies: ["PLN"],
            Search: "edo", Direction: TransactionFlow.In, Labels: ["Rent"]), ct);

        Assert.Equal([_first], days);
        Assert.NotNull(sent);
        Assert.Equal((_start, _end, "edo", TransactionFlow.In), (sent.Start, sent.End, sent.Search, sent.Direction));
        Assert.Equal(["PLN"], sent.Currencies);
        Assert.Equal(["Rent"], sent.Labels);
    }

    [Fact]
    public async Task RejectsAReversedRange() =>
        await Assert.ThrowsAsync<ArgumentException>(() => Service.GetDays(_userId, new TransactionLogQuery(_end, _start), TestContext.Current.CancellationToken));
}