using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class MoneyFlowConversionTests
{
    private static readonly DateTime _start = new(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICurrencyExchangeService> _exchange = new(MockBehavior.Strict);
    private readonly RecordingLogger _logger = new();

    [Fact]
    public async Task SumByDayAsync_SameCurrency_KeepsTheAmountsWithoutAskingForRates()
    {
        var result = await Sum([new(_start, 10m, DefaultCurrency.PLN), new(_start.AddHours(5), -3m, DefaultCurrency.PLN)], DefaultCurrency.PLN);

        Assert.Equal(7m, Assert.Single(result).Value);
        Assert.Empty(_logger.Warnings);
    }

    [Fact]
    public async Task SumByDayAsync_ForeignCurrency_UsesThePostingDateRate_AndCarriesTheLastRateAcrossGaps()
    {
        SetupRates("USD", "PLN", [(_start, 4m), (_start.AddDays(2), 5m)]);

        var result = await Sum(
            [new(_start, 10m, DefaultCurrency.USD), new(_start.AddDays(1), 10m, DefaultCurrency.USD), new(_start.AddDays(2), -10m, DefaultCurrency.USD)],
            DefaultCurrency.PLN);

        Assert.Equal([40m, 40m, -50m], result.OrderBy(x => x.Key).Select(x => x.Value));
    }

    [Fact]
    public async Task SumByDayAsync_FlowBeforeTheFirstPublishedRate_UsesTheFirstRate()
    {
        SetupRates("USD", "PLN", [(_start.AddDays(1), 4m)]);

        var result = await Sum([new(_start, 10m, DefaultCurrency.USD)], DefaultCurrency.PLN);

        Assert.Equal(40m, Assert.Single(result).Value);
        Assert.Empty(_logger.Warnings);
    }

    [Fact]
    public async Task SumByDayAsync_MinorSourceUnit_ConvertsThroughItsMajorCurrency()
    {
        SetupRates("GBP", "PLN", [(_start, 5m)]);

        var result = await Sum([new(_start, 1_000m, new Currency(9, "GBX", "p"))], DefaultCurrency.PLN);

        Assert.Equal(50m, Assert.Single(result).Value);
    }

    [Fact]
    public async Task SumByDayAsync_MinorTargetUnit_ConvertsThroughItsMajorCurrency()
    {
        SetupRates("PLN", "GBP", [(_start, 0.2m)]);

        var result = await Sum([new(_start, 50m, DefaultCurrency.PLN)], new Currency(9, "GBX", "p"));

        Assert.Equal(1_000m, Assert.Single(result).Value);
    }

    [Fact]
    public async Task SumByDayAsync_CurrencyWithoutAnyRateInTheRange_IsLeftOutWithAWarning()
    {
        SetupRates("USD", "PLN", []);

        var result = await Sum([new(_start, 10m, DefaultCurrency.PLN), new(_start, 99m, DefaultCurrency.USD)], DefaultCurrency.PLN);

        Assert.Equal(10m, Assert.Single(result).Value);
        var warning = Assert.Single(_logger.Warnings);
        Assert.Contains("USD", warning);
        Assert.Contains("PLN", warning);
    }

    [Fact]
    public async Task SumByDayAsync_ReportsOnlyTheDistinctUnpricedFlowCurrenciesAndUsesTheirActualCodes()
    {
        SetupRates("GBP", "PLN", []);
        SetupRates("USD", "PLN", [(_start, 4m)]);
        HashSet<string> skipped = new(StringComparer.OrdinalIgnoreCase);
        var pence = new Currency(3, " gbx ", "p");

        var result = await MoneyFlowConversion.SumByDayAsync(
            [new(_start, 10m, pence), new(_start, 20m, pence), new(_start, 2m, DefaultCurrency.USD),
             new(_start, 3m, new Currency(4, "GBP", "£"))],
            DefaultCurrency.PLN, _start, _start.AddDays(2), new MoneyFlowRateCache(_exchange.Object), _logger, skipped, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(8m, Assert.Single(result).Value);
        Assert.Equal(["GBP", "GBX"], skipped.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SumByDayAsync_LegsSharingTheRequestCache_LoadEachRateSeriesOnce()
    {
        // Simulate a provider publishing a different rate between loading the two legs.
        var loads = 0;
        _exchange.Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(c => c.ShortName == "USD"), It.Is<Currency>(c => c.ShortName == "PLN"), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [(_start, ++loads == 1 ? 4m : 5m)]);
        var cache = new MoneyFlowRateCache(_exchange.Object);

        var cash = await MoneyFlowConversion.SumByDayAsync([new(_start, -10m, DefaultCurrency.USD)], DefaultCurrency.PLN, _start, _start.AddDays(2), cache, _logger, cancellationToken: TestContext.Current.CancellationToken);
        var bonds = await MoneyFlowConversion.SumByDayAsync([new(_start, 10m, DefaultCurrency.USD)], DefaultCurrency.PLN, _start, _start.AddDays(2), cache, _logger, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, loads);
        Assert.Equal(0m, cash[_start] + bonds[_start]);
    }

    private Task<Dictionary<DateTime, decimal>> Sum(MoneyFlowAmount[] flows, Currency target) =>
        MoneyFlowConversion.SumByDayAsync(flows, target, _start, _start.AddDays(2), new MoneyFlowRateCache(_exchange.Object), _logger,
            cancellationToken: TestContext.Current.CancellationToken);

    private void SetupRates(string from, string to, List<(DateTime Date, decimal? Value)> rates) =>
        _exchange.Setup(x => x.GetExchangeRateAsync(
                It.Is<Currency>(c => c.ShortName == from), It.Is<Currency>(c => c.ShortName == to), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rates);

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}