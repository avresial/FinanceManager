using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Identity.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class CurrencyBalanceServiceTests
{
    private readonly DateTime _startDate = new(DateTime.UtcNow.Year - 1, 1, 1);
    private readonly DateTime _endDate = DateTime.UtcNow;

    private static readonly Currency _eur = new(2, "EUR", "€");

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly CurrencyBalanceService _balanceService;

    public CurrencyBalanceServiceTests()
    {
        _balanceService = new CurrencyBalanceService(_ledger, CreateCurrencyRepository(DefaultCurrency.PLN, DefaultCurrency.USD, _eur),
            new MoneyFlowRateCache(_exchange.Object), NullLogger<CurrencyBalanceService>.Instance);
    }

    internal static ICurrencyRepository CreateCurrencyRepository(params Currency[] currencies)
    {
        var repository = new Mock<ICurrencyRepository>();
        repository.Setup(x => x.GetCurrency(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, CancellationToken _) => currencies.FirstOrDefault(c => c.Id == id));
        return repository.Object;
    }

    [Fact]
    public async Task GetClosingBalance_ConvertsHeldCashAgainWhenTheRateChangesWithoutAFlow()
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(0, start.AddDays(-1), 100m)
            .Add(0, start.AddDays(2).AddHours(9), 50m)
            .Add(2, start.AddDays(1).AddHours(9), 30m)
            .Add(0, start.AddDays(2).AddHours(10), -20m);

        _exchange.Setup(x => x.GetExchangeRateAsync(_eur, DefaultCurrency.PLN, start, start.AddDays(3), It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 4m), (start.AddDays(3), 5m)]);

        var result = await _balanceService.GetClosingBalance(1, DefaultCurrency.PLN, start, start.AddDays(3), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([100m, 220m, 250m, 280m], result.Select(x => x.Value));
        _exchange.Verify(x => x.GetExchangeRateAsync(_eur, DefaultCurrency.PLN, start, start.AddDays(3), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetClosingBalance_Unfiltered_StartsFromTheBalanceBeforeTheRange_AndAcceptsNegativeGuestIds()
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(0, start.AddDays(-10), 70m).Add(0, start.AddDays(-3), -5m);

        var result = await _balanceService.GetClosingBalance(-3, DefaultCurrency.PLN, start, start.AddDays(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([65m, 65m], result.Select(x => x.Value));
    }

    // Every entry is converted into the requested currency at its posting-date rate before the days are summed.
    [Fact]
    public async Task GetFlows_Unfiltered_ConvertEachEntryAtItsPostingDateRateAndIgnoreOutOfRangeOnes()
    {
        var start = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(0, start.AddDays(-2), 500m)
            .Add(0, start.AddDays(1), 100m)
            .Add(_eur.Id, start.AddDays(1).AddHours(2), -30m)
            .Add(0, start.AddDays(10), 230m);
        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "EUR"), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>()))
            .ReturnsAsync([(start, 4m)]);

        var inflow = await _balanceService.GetInflow(1, DefaultCurrency.PLN, start, start.AddDays(3));
        var outflow = await _balanceService.GetOutflow(1, DefaultCurrency.PLN, start, start.AddDays(3));
        var net = await _balanceService.GetNetCashFlow(1, DefaultCurrency.PLN, start, start.AddDays(3), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([0m, 100m, 0m, 0m], inflow.Select(x => x.Value));
        Assert.Equal([0m, -120m, 0m, 0m], outflow.Select(x => x.Value));
        Assert.Equal([0m, -20m, 0m, 0m], net.Select(x => x.Value));
    }

    [Fact]
    public async Task GetNetCashFlow_LeavesOutCurrenciesWithoutARateAndEntriesOfAnUnknownCurrency()
    {
        var start = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        _ledger.Add(0, start, 100m).Add(DefaultCurrency.USD.Id, start, 40m).Add(77, start, 5m);
        _exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var net = await _balanceService.GetNetCashFlow(1, DefaultCurrency.PLN, start, start.AddDays(1), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([100m, 0m], net.Select(x => x.Value));
    }
}