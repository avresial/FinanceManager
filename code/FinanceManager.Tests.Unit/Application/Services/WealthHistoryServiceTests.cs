using FinanceManager.Application.MoneyFlow.NetWorth;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class WealthHistoryServiceTests
{
    private const int _userId = 1;
    private const int _plnId = 0;
    private const int _eurId = 2;
    private static readonly DateTime _day = new(2016, 3, 10, 0, 0, 0, DateTimeKind.Utc);

    private readonly InMemoryOwnerLedger _cash = new();
    private readonly InMemoryOwnerLedger _bonds = new();
    private readonly Mock<IInvestmentTransactionRepository> _investments = new();
    private readonly Mock<IDividendPaymentRepository> _dividends = new();

    private Task<WealthHistory> Read(int userId = _userId) =>
        new WealthHistoryService(_cash, _bonds, _investments.Object, _dividends.Object).GetWealthHistory(userId, TestContext.Current.CancellationToken);

    [Fact]
    public async Task NoData_IsNeither() => Assert.Equal(new WealthHistory(false, false), await Read());

    [Fact]
    public async Task DebtPaidOffYearsAgo_StillCounts()
    {
        _cash.Add(_plnId, _day, 100m).Add(_plnId, _day.AddDays(1), -300m).Add(_plnId, _day.AddDays(40), 900m);

        Assert.Equal(new WealthHistory(true, true), await Read());
    }

    [Fact]
    public async Task OnlyEverOwing_IsNoAsset()
    {
        _cash.Add(_plnId, _day, -300m).Add(_plnId, _day.AddDays(1), 300m);

        Assert.Equal(new WealthHistory(false, true), await Read());
    }

    [Fact]
    public async Task CashSpentToZero_WasAnAsset_AndNeverALiability()
    {
        _cash.Add(_plnId, _day, 300m).Add(_plnId, _day.AddDays(1), -300m);

        Assert.Equal(new WealthHistory(true, false), await Read());
    }

    [Fact]
    public async Task CurrenciesDoNotOffsetEachOther()
    {
        _cash.Add(_plnId, _day, 1000m).Add(_eurId, _day, -1m);

        Assert.Equal(new WealthHistory(true, true), await Read());
    }

    [Fact]
    public async Task EntriesOfOneDayNet_BecauseTheirOrderIsArbitrary()
    {
        _cash.Add(_plnId, _day, -50m).Add(_plnId, _day.AddHours(5), 200m);

        Assert.Equal(new WealthHistory(true, false), await Read());
    }

    [Fact]
    public async Task FutureCash_DoesNotCountYet()
    {
        _cash.Add(_plnId, _day, 10m).Add(_plnId, DateTime.UtcNow.AddDays(2), -500m);

        Assert.Equal(new WealthHistory(true, false), await Read());
    }

    [Theory]
    [InlineData("bond")]
    [InlineData("trade")]
    [InlineData("dividend")]
    public async Task EveryOtherKindOfAssetCounts_BesideADebt(string kind)
    {
        _cash.Add(_plnId, _day, -10m);
        if (kind == "bond") _bonds.Add(5, _day, 1m).Add(5, _day.AddDays(1), -1m);
        if (kind == "trade") _investments.Setup(x => x.HasAnyByUser(-7, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        if (kind == "dividend") _dividends.Setup(x => x.HasPayments(-7, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Assert.Equal(new WealthHistory(true, true), await Read(userId: -7));
    }

    [Fact]
    public async Task RejectsUserIdZero() => await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Read(0));
}