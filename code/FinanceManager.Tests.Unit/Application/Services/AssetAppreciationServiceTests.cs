using FinanceManager.Application.MoneyFlow.Assets;
using FinanceManager.Application.MoneyFlow.Balances;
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
using Microsoft.Extensions.Logging.Abstractions;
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
        // Each quote answers only in the currency its group is valued in, so valuing a group in another currency would lose it.
        (long Id, string Currency, string ValuedIn, decimal Quote)[] listings =
        [
            (1, "USD", "USD", 120m),
            (2, "EUR", "EUR", 60m),
            (3, "GBX", "GBP", 5m),
            (4, "EUR", "EUR", 0m),
        ];
        // Listing 1 also holds a buy recorded in EUR, converted to USD at the trade-date rate of 1.2 from the shared inputs.
        (long ListingId, decimal Units, decimal UnitPrice, string Currency)[] buys =
        [
            (1, 10m, 100m, "USD"),
            (1, 5m, 100m, "EUR"),
            (2, 5m, 50m, "EUR"),
            (3, 10m, 450m, "GBX"),
            (4, 2m, 40m, "EUR"),
        ];
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(x => x.GetHoldingsByUserAsOf(_userId, It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. buys.GroupBy(b => b.ListingId).Select(g => new InvestmentHolding(g.Key, $"T{g.Key}", "", AssetType.ETF, g.Sum(b => b.Units)))]);
        trades.Setup(x => x.GetCapitalFlowInputsByUser(_userId, DateOnly.FromDateTime(_asOf), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. buys.Select((b, i) => new IInvestmentTransactionRepository.UserCapitalFlowInput(
                i + 1, b.ListingId, _tradeDate, InvestmentTransactionType.Buy, b.Units, b.UnitPrice, null, b.Currency))]);
        var listingRepository = new Mock<IAssetListingRepository>();
        listingRepository.Setup(x => x.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. listings.Select(l => new AssetListing { Id = l.Id, Ticker = $"T{l.Id}", TradingCurrency = l.Currency })]);
        var prices = new Mock<IInvestmentPriceProvider> { CallBase = true };
        foreach (var listing in listings)
            prices.Setup(x => x.GetPriceInTargetCurrencyAsync(listing.Id, It.Is<Currency>(c => c.ShortName == listing.ValuedIn),
                    It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(listing.Quote);
        var quotes = new Mock<IPriceQuoteRepository>();
        quotes.Setup(x => x.GetFirstQuoteTimes(It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, DateTimeOffset>());
        var exchange = new Mock<ICurrencyExchangeService>();
        List<(DateTime Date, decimal? Value)> eurToUsd = [(_tradeDate.ToDateTime(TimeOnly.MinValue), 1.2m)];
        exchange.Setup(x => x.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "EUR"), It.Is<Currency>(c => c.ShortName == "USD"),
                It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(eurToUsd);
        var service = CreateService(trades, listingRepository, prices, quotes, exchange.Object);

        var groups = await service.GetByCurrencyAsync(_userId, TransactionKind.Investment, _asOf, new HashSet<string>(), TestContext.Current.CancellationToken);

        // Each group stays in its own currency: USD adds 1000 to the EUR buy of 500 × 1.2; EUR adds the quoted 300/250 to the
        // unquoted 80 at cost; GBX pence become GBP.
        Assert.Equal<AssetAppreciationGroup>(
        [
            new("EUR", 330m, 380m, 2, 0, 1),
            new("GBP", 45m, 50m, 1, 0, 0),
            new("USD", 1600m, 1800m, 1, 0, 0),
        ], groups);
        // One read in total, and it is the owner's history up to the as-of day.
        trades.Verify(x => x.GetCapitalFlowInputsByUser(It.IsAny<long>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Once);
        trades.Verify(x => x.GetCapitalFlowInputsByUser(_userId, DateOnly.FromDateTime(_asOf), It.IsAny<CancellationToken>()), Times.Once);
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
        Mock<IInvestmentPriceProvider> prices, Mock<IPriceQuoteRepository> quotes, ICurrencyExchangeService? exchange = null)
    {
        exchange ??= Mock.Of<ICurrencyExchangeService>();
        var capital = new InvestmentCapitalSeriesService(trades.Object, exchange);
        var valuation = new InvestmentValuationService(trades.Object, prices.Object, capital, quotes.Object,
            new MoneyFlowRateCache(exchange), NullLogger<InvestmentValuationService>.Instance);
        var investments = new AssetsServiceInvestment(valuation, trades.Object, capital, Mock.Of<IDividendPaymentRepository>());
        return new AssetAppreciationService(Mock.Of<IBondTransactionReader>(), new BondDashboardContext(Mock.Of<IBondDetailsRepository>()),
            Mock.Of<IBondUnrealizedGainLossCalculator>(), trades.Object, listings.Object, investments);
    }
}