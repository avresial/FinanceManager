using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Portfolio.Valuation.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Trait("Category", "Unit")]
public class InvestmentDailyValuesTests
{
    private const int _owner = 7;
    private static readonly DateTime _start = new(2024, 6, 11, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime _bought = _start.AddDays(-5);

    [Theory]
    [InlineData(20, 1, 164)]
    [InlineData(0, 1, null)]
    public async Task BeforeTheFirstQuote_UsesThePurchaseCostAtTheTradeDateRateWhenItIsKnown(int unitPrice, int fee, int? cost)
    {
        var quotedFrom = _start.AddDays(1);

        var values = await ReadAsync(unitPrice, fee, new Dictionary<DateTime, PriceQuote> { [quotedFrom] = Quote(30m), [quotedFrom.AddDays(1)] = Quote(31m) },
            quotedFrom, [(_bought, 4m), (_start, 5m)]);

        Assert.Equal([new(_start, 1, cost, "PLN", true), new(quotedFrom, 1, 60m, "USD", false), new InvestmentDayValue(quotedFrom.AddDays(1), 1, 62m, "USD", false)], values);
    }

    [Fact]
    public async Task PurchaseOnADayWithoutARate_UsesTheRateBeforeIt_AndNeverALaterOne()
    {
        var before = await ReadAsync(20, 0, [], null, [(_bought.AddDays(-2), 4m), (_bought.AddDays(1), 9m)]);
        var onlyLater = await ReadAsync(20, 0, [], null, [(_start.AddDays(1), 9m)]);

        Assert.Equal([160m, 160m, 160m], before.Select(value => value.Value));
        Assert.Equal([null, 360m, 360m], onlyLater.Select(value => value.Value));
    }

    [Fact]
    public async Task PreviouslyQuotedHoldingWithoutAPrice_HasNoValue()
    {
        var values = await ReadAsync(20, 0, [], _start.AddDays(-20), [(_bought, 4m)]);

        Assert.Equal(3, values.Count);
        Assert.All(values, value => Assert.Null(value.Value));
    }

    private static PriceQuote Quote(decimal price) => new() { Price = price, Currency = "USD" };

    // Two units bought in dollars five days before the three-day range, with costs asked for in zloty.
    private static async Task<IReadOnlyList<InvestmentDayValue>> ReadAsync(decimal unitPrice, decimal fee,
        Dictionary<DateTime, PriceQuote> quotes, DateTime? firstQuote, List<(DateTime Date, decimal? Value)> rates)
    {
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(r => r.GetValuationInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IInvestmentTransactionRepository.UserValuationInputs([new(1, 2m), new(2, 9m)], []));
        trades.Setup(r => r.GetCapitalFlowInputsByUser(_owner, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new(1, 1, DateOnly.FromDateTime(_bought), InvestmentTransactionType.Buy, 2m, unitPrice, fee, "USD")]);
        var prices = new Mock<IInvestmentPriceProvider>();
        prices.Setup(p => p.GetNativePriceSeriesAsync(It.IsAny<IReadOnlyList<long>>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, IReadOnlyDictionary<DateTime, PriceQuote>> { [1] = quotes });
        var repository = new Mock<IPriceQuoteRepository>();
        repository.Setup(q => q.GetFirstQuoteTimes(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstQuote is DateTime first ? new Dictionary<long, DateTimeOffset> { [1] = first } : []);
        var exchange = new Mock<ICurrencyExchangeService>();
        exchange.Setup(x => x.GetExchangeRateAsync(It.IsAny<Currency>(), It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Currency _, Currency _, DateTime start, DateTime end, CancellationToken _) => [.. rates.Where(rate => rate.Date >= start && rate.Date <= end)]);
        var service = new InvestmentValuationService(trades.Object, prices.Object, new InvestmentCapitalSeriesService(trades.Object, exchange.Object),
            repository.Object, new MoneyFlowRateCache(exchange.Object), NullLogger<InvestmentValuationService>.Instance);

        // Listing 2 was not asked for, so it has no rows.
        return await service.GetDailyValuesAsync(_owner, DefaultCurrency.PLN, _start, _start.AddDays(2), new HashSet<long> { 1 }, TestContext.Current.CancellationToken);
    }
}