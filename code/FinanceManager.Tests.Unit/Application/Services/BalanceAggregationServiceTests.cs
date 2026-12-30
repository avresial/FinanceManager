using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Identity.Services;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.MoneyFlow.Services;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class BalanceAggregationServiceTests
{
    private readonly Mock<IBalanceServiceTyped> _service1 = new();
    private readonly Mock<IBalanceServiceTyped> _service2 = new();
    private readonly BalanceService _balanceService;

    public BalanceAggregationServiceTests()
    {
        SetupDefaults(_service1);
        SetupDefaults(_service2);
        _balanceService = new([_service1.Object, _service2.Object]);
    }

    private static void SetupDefaults(Mock<IBalanceServiceTyped> mock)
    {
        mock.Setup(x => x.GetInflow(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>())).ReturnsAsync([]);
        mock.Setup(x => x.GetOutflow(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>())).ReturnsAsync([]);
        mock.Setup(x => x.GetNetCashFlow(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        mock.Setup(x => x.GetCapital(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>())).ReturnsAsync([]);
        mock.Setup(x => x.GetClosingBalance(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    [Fact]
    public async Task GetNetCashFlow_StopsBeforeNextLegWhenCanceled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var date = new DateTime(2024, 1, 1);
        _service1.Setup(x => x.GetNetCashFlow(1, DefaultCurrency.PLN, date, date, null, cancellation.Token))
            .ReturnsAsync(() =>
            {
                cancellation.Cancel();
                return [];
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _balanceService.GetNetCashFlow(1, DefaultCurrency.PLN, date, date, cancellationToken: cancellation.Token));

        _service2.Verify(x => x.GetNetCashFlow(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(),
            It.IsAny<DateTime>(), It.IsAny<ISet<string>?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetClosingBalance_AggregatesValuesFromTypedServices()
    {
        var date = new DateTime(2024, 1, 1);
        _service1.Setup(x => x.GetClosingBalance(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync([new(date, 10)]);
        _service2.Setup(x => x.GetClosingBalance(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<ISet<string>>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync([new(date, 15)]);

        var result = await _balanceService.GetClosingBalance(1, DefaultCurrency.PLN, date, date, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(result);
        Assert.Equal(25, result[0].Value);
    }

    [Fact]
    public async Task GetCapital_AggregatesValuesFromTypedServices()
    {
        var date = new DateTime(2024, 1, 1);
        _service1.Setup(x => x.GetCapital(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
                 .ReturnsAsync([new(date, 10)]);
        _service2.Setup(x => x.GetCapital(It.IsAny<int>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
                 .ReturnsAsync([new(date, 15)]);

        var result = await _balanceService.GetCapital(1, DefaultCurrency.PLN, date, date);

        Assert.Single(result);
        Assert.Equal(25, result[0].Value);
    }
}