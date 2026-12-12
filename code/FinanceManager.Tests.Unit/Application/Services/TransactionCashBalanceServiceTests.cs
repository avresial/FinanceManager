using FinanceManager.Application.Dashboard;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Transactions.Cash.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class TransactionCashBalanceServiceTests
{
    private const int _owner = 42;
    private static readonly DateTime _start = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _end = _start.AddDays(3).AddHours(12);

    [Fact]
    public async Task AllCurrencies_KeepSeparateBalancesAndSkipChart()
    {
        var result = await ReadAsync(null, 100m);

        Assert.Equal(
            [new CashBalanceSummaryDto("PLN", 75m, -25m, -25m), new CashBalanceSummaryDto("USD", -10m, 10m, 50m)],
            result.Balances);
        Assert.Empty(result.Series);
    }

    [Theory]
    [InlineData(100, 75, -25)]
    [InlineData(-100, -125, -25)]
    [InlineData(0, -25, null)]
    public async Task OneCurrency_CountsFirstDayInChangeAndExtendsSeriesToRangeEnd(int opening, int closing, int? percent)
    {
        var result = await ReadAsync(["PLN"], opening);

        Assert.Equal(new CashBalanceSummaryDto("PLN", closing, -25m, percent), Assert.Single(result.Balances));
        Assert.Equal(
            [new CashBalancePointDto(_start, opening - 35), new CashBalancePointDto(_start.AddDays(2), closing), new CashBalancePointDto(_end.Date, closing)],
            result.Series);
    }

    [Fact]
    public async Task CashOnlyPln_ShowsChartEvenWithUsdInCatalog_AndUsdSelectionIsEmpty()
    {
        var all = await ReadAsync(null, 100m, ["PLN"]);
        Assert.Equal("PLN", Assert.Single(all.Balances).Currency);
        Assert.NotEmpty(all.Series);

        var mixedSelection = await ReadAsync(["PLN", "USD"], 100m, ["PLN"]);
        Assert.Equal(Assert.Single(all.Balances), Assert.Single(mixedSelection.Balances));
        Assert.Equal(all.Series, mixedSelection.Series);

        var usd = await ReadAsync(["USD"], 100m, ["PLN"]);
        Assert.Empty(usd.Balances);
        Assert.Empty(usd.Series);
    }

    [Fact]
    public async Task OneDay_PlotsOpeningAndClosing()
    {
        var end = _start.AddHours(12);
        var result = await ReadAsync(["PLN"], 100m, end: end);

        Assert.Equal([new CashBalancePointDto(_start, 100m), new CashBalancePointDto(end, 65m)], result.Series);
    }

    private static Task<TransactionCashBalanceDto> ReadAsync(string[]? selected, decimal opening, string[]? cashCodes = null, DateTime? end = null)
    {
        var rangeEnd = end ?? _end;
        var cash = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        cash.Setup(reader => reader.GetCurrencies(_owner, It.IsAny<CancellationToken>())).ReturnsAsync(cashCodes ?? ["PLN", "USD"]);
        cash.Setup(reader => reader.GetValueRange(_owner, _start, rangeEnd, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OwnerLedgerRange(
                [new(DefaultCurrency.PLN.Id, opening, _start.AddDays(-1), _start.AddDays(-1)), new(DefaultCurrency.USD.Id, -20m, _start.AddDays(-1), null)],
                new OwnerLedgerPoint[] {new(DefaultCurrency.PLN.Id, 1, _start, -35m), new(DefaultCurrency.USD.Id, 2, _start, 10m),
                 new(DefaultCurrency.PLN.Id, 3, _start.AddDays(2), 10m)}.Where(point => point.PostingDate <= rangeEnd).ToArray()));
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(repository => repository.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(new[] { DefaultCurrency.USD, DefaultCurrency.PLN }.ToAsyncEnumerable());
        return new TransactionCashBalanceService(cash.Object, currencies.Object)
            .GetAsync(_owner, new TransactionLogQuery(_start, rangeEnd, Currencies: selected), TestContext.Current.CancellationToken);
    }
}