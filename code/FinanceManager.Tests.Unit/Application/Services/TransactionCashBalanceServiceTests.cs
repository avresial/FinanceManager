using FinanceManager.Application.Dashboard;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.Dashboard.Services;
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

    private static Task<TransactionCashBalanceDto> ReadAsync(string[]? selected, decimal opening)
    {
        var cash = new Mock<ICashTransactionReader>(MockBehavior.Strict);
        cash.Setup(reader => reader.GetValueRange(_owner, _start, _end, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OwnerLedgerRange(
                [new(DefaultCurrency.PLN.Id, opening, _start.AddDays(-1)), new(DefaultCurrency.USD.Id, -20m, _start.AddDays(-1))],
                [new(DefaultCurrency.PLN.Id, 1, _start, -35m), new(DefaultCurrency.USD.Id, 2, _start, 10m),
                 new(DefaultCurrency.PLN.Id, 3, _start.AddDays(2), 10m)]));
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(repository => repository.GetCurrencies(It.IsAny<CancellationToken>()))
            .Returns(new[] { DefaultCurrency.USD, DefaultCurrency.PLN }.ToAsyncEnumerable());
        var log = new Mock<ITransactionLogService>(MockBehavior.Strict);
        log.Setup(service => service.GetCurrencies(_owner, It.IsAny<CancellationToken>())).ReturnsAsync(["USD", "PLN"]);

        return new TransactionCashBalanceService(cash.Object, currencies.Object, log.Object)
            .GetAsync(_owner, new TransactionLogQuery(_start, _end, Currencies: selected), TestContext.Current.CancellationToken);
    }
}