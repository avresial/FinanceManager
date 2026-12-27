using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class ClosingBalanceCurrencyTests
{
    private static readonly Currency _gbx = new(51, "GBX", "p");
    private static readonly Currency _gbp = new(52, "GBP", "£");

    private readonly InMemoryOwnerLedger _ledger = new();
    private readonly Mock<ICurrencyExchangeService> _exchange = new();
    private readonly CurrencyBalanceService _service;

    public ClosingBalanceCurrencyTests()
    {
        _service = new CurrencyBalanceService(_ledger,
            CurrencyBalanceServiceTests.CreateCurrencyRepository(DefaultCurrency.PLN, DefaultCurrency.USD, _gbx, _gbp),
            new MoneyFlowRateCache(_exchange.Object), NullLogger<CurrencyBalanceService>.Instance);
    }

    [Fact]
    public async Task GetClosingBalance_ConvertsGbxAndGbpThroughASingleGbpRateSeries()
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(1);
        _ledger.Add(_gbx.Id, start.AddDays(-1), 300m)
            .Add(_gbp.Id, start.AddDays(-1), -1m);

        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "GBP"), DefaultCurrency.PLN, start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(start, 5m), (end, 6m)]);

        var result = await _service.GetClosingBalance(1, DefaultCurrency.PLN, start, end, cancellationToken: TestContext.Current.CancellationToken);

        // 300 GBX = 3 GBP: day one 3×5 − 1×5 = 10, day two 3×6 − 1×6 = 12.
        Assert.Equal([10m, 12m], result.Select(x => x.Value));
        _exchange.Verify(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "GBP"), DefaultCurrency.PLN, start, end, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetClosingBalance_ConvertsToTargetMinorUnit_AndReportsMissingRatesAsSkipped()
    {
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddDays(1);
        _ledger.Add(_gbx.Id, start.AddDays(-1), 300m)
            .Add(_gbp.Id, start.AddDays(-1), -1m)
            .Add(DefaultCurrency.USD.Id, start.AddDays(-1), 100m);

        // An empty USD→GBP series leaves the USD holding without a rate for either day.
        _exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"), It.IsAny<Currency>(), start, end, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var skipped = new HashSet<string>();
        var result = await _service.GetClosingBalance(1, _gbx, start, end, skipped, cancellationToken: TestContext.Current.CancellationToken);

        // The GBP liability offsets one hundred of the three hundred GBX.
        Assert.Equal([200m, 200m], result.Select(x => x.Value));
        Assert.Equal("USD", Assert.Single(skipped));
    }
}