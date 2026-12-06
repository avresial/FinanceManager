using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Assets.Services;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Dashboard.Dtos;
using FinanceManager.Domain.MoneyFlow.Entities;
using FinanceManager.Domain.Portfolio.Dividends.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Bonds.Services;
using FinanceManager.Domain.Transactions.Investments.Dtos;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services;

[Collection("Application")]
[Trait("Category", "Unit")]
public class AssetAppreciationServiceTests
{
    private const int _userId = 7;
    private static readonly DateTime _asOf = new(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly _tradeDate = new(2026, 11, 2);

    [Fact]
    public async Task Investments_ReadTheCapitalHistoryOnceForEveryCurrencyGroup()
    {
        // Listing 1 (USD) and 2 (EUR) are quoted; listing 4 (EUR) has no quote and falls back to its cost; listing 3 trades in GBX.
        (long Id, string Currency, decimal Units, decimal UnitPrice, string TradeCurrency, decimal Quote)[] positions =
        [
            (1, "USD", 10m, 100m, "USD", 120m),
            (2, "EUR", 5m, 50m, "EUR", 60m),
            (3, "GBX", 10m, 450m, "GBX", 5m),
            (4, "EUR", 2m, 40m, "EUR", 0m),
        ];
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(x => x.GetHoldingsByUserAsOf(_userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. positions.Select(p => new InvestmentHolding(p.Id, $"T{p.Id}", "", AssetType.ETF, p.Units))]);
        trades.Setup(x => x.GetCapitalFlowInputsByUser(_userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. positions.Select(p => new IInvestmentTransactionRepository.UserCapitalFlowInput(
                p.Id, p.Id, _tradeDate, InvestmentTransactionType.Buy, p.Units, p.UnitPrice, null, p.TradeCurrency))]);
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. positions.Select(p => new AssetListing { Id = p.Id, Ticker = $"T{p.Id}", TradingCurrency = p.Currency })]);
        var prices = new Mock<IInvestmentPriceProvider>();
        foreach (var position in positions)
            prices.Setup(x => x.GetPriceInTargetCurrencyAsync(position.Id, It.IsAny<Currency>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(position.Quote);
        var quotes = new Mock<IPriceQuoteRepository>();
        quotes.Setup(x => x.GetFirstQuoteTimes(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, DateTimeOffset>());
        var service = CreateService(trades, listings, prices, quotes);

        var groups = await service.GetByCurrencyAsync(_userId, TransactionKind.Investment, _asOf, new HashSet<string>(), TestContext.Current.CancellationToken);

        // Each group stays in its own currency: EUR adds the quoted 300/250 to the unquoted 80 at cost; GBX pence become GBP.
        Assert.Equal<AssetAppreciationGroup>(
        [
            new("EUR", 330m, 380m, 2, 0, 1),
            new("GBP", 45m, 50m, 1, 0, 0),
            new("USD", 1000m, 1200m, 1, 0, 0),
        ], groups);
        trades.Verify(x => x.GetCapitalFlowInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Investments_DoNotReadTheCapitalHistoryWhenNoGroupNeedsAValuation()
    {
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(x => x.GetHoldingsByUserAsOf(_userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new InvestmentHolding(1, "T1", "", AssetType.ETF, 3m)]);
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new AssetListing { Id = 1, Ticker = "T1", TradingCurrency = "USD" }]);
        var service = CreateService(trades, listings, new Mock<IInvestmentPriceProvider>(), new Mock<IPriceQuoteRepository>());

        var groups = await service.GetByCurrencyAsync(_userId, TransactionKind.Investment, _asOf, new HashSet<string> { "EUR" }, TestContext.Current.CancellationToken);

        Assert.Empty(groups);
        trades.Verify(x => x.GetCapitalFlowInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static AssetAppreciationService CreateService(Mock<IInvestmentTransactionRepository> trades, Mock<IAssetListingRepository> listings,
        Mock<IInvestmentPriceProvider> prices, Mock<IPriceQuoteRepository> quotes)
    {
        var capital = new InvestmentCapitalSeriesService(trades.Object, Mock.Of<ICurrencyExchangeService>());
        var valuation = new InvestmentValuationService(trades.Object, prices.Object, capital, quotes.Object);
        var investments = new AssetsServiceInvestment(valuation, trades.Object, capital, Mock.Of<IDividendPaymentRepository>());
        return new AssetAppreciationService(Mock.Of<IBondTransactionReader>(), new BondDashboardContext(Mock.Of<IBondDetailsRepository>()),
            Mock.Of<IBondUnrealizedGainLossCalculator>(), trades.Object, listings.Object, investments);
    }
}