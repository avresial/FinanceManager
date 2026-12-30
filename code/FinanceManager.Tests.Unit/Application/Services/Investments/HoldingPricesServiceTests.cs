using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.Portfolio.Valuation;
using FinanceManager.Application.Transactions.Bonds.Valuation;
using FinanceManager.Domain.Assets.Entities;
using FinanceManager.Domain.Assets.Repositories;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Shared;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FinanceManager.Tests.Unit.Application.Services.Investments;

[Trait("Category", "Unit")]
public class HoldingPricesServiceTests
{
    [Fact]
    public void MissingBuyPrice_InvalidatesTheRemainingBasisUntilThePositionCloses()
    {
        var date = new DateOnly(2025, 6, 8);
        List<IInvestmentTransactionRepository.UserCapitalFlowInput> trades =
        [
            new(1, 1, date, InvestmentTransactionType.Buy, 2, 0, null, "PLN"),
            new(2, 1, date, InvestmentTransactionType.Buy, 1, 30, null, "PLN"),
            new(3, 1, date, InvestmentTransactionType.Sell, 1, 40, null, "PLN")
        ];
        decimal? Cost() => InvestmentCapitalSeriesService.RemainingCost(trades, DefaultCurrency.PLN, date.ToDateTime(TimeOnly.MinValue),
            new Dictionary<string, IReadOnlyDictionary<DateTime, decimal>>());
        Assert.Null(Cost());
        trades.Add(new(4, 1, date, InvestmentTransactionType.Sell, 2, 40, null, "PLN"));
        trades.Add(new(5, 1, date, InvestmentTransactionType.Buy, 2, 25, null, "PLN"));
        Assert.Equal(50m, Cost());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedFxHistory_CoversWeekendBuysPartialSalesBondsAndAMissingPair(bool providerFails)
    {
        var ct = TestContext.Current.CancellationToken;
        var end = new DateTime(2025, 6, 8, 0, 0, 0, DateTimeKind.Utc);
        var date = DateOnly.FromDateTime(end);
        var firstBuy = date.AddYears(-2);
        var trades = new Mock<IInvestmentTransactionRepository>();
        trades.Setup(t => t.GetHoldingsByUserAsOf(7, date, ct)).ReturnsAsync([
            new(1, "A", "X", AssetType.Stock, 3),
            new(2, "B", "Y", AssetType.ETF, 1)
        ]);
        trades.Setup(t => t.GetCapitalFlowInputsByUser(7, date, ct)).ReturnsAsync([
            new(1, 1, firstBuy, InvestmentTransactionType.Buy, 2, 10, 2, "USD"),
            new(2, 1, date.AddDays(-1), InvestmentTransactionType.Buy, 2, 20, null, "USD"),
            new(3, 1, date, InvestmentTransactionType.Sell, 1, 30, null, "USD"),
            new(4, 2, date, InvestmentTransactionType.Buy, 1, 5, null, "EUR")
        ]);
        var quotes = new Mock<IPriceQuoteRepository>();
        quotes.Setup(q => q.GetRangeBestFirst(It.IsAny<IReadOnlyCollection<long>>(), end.AddYears(-1).AddDays(1),
            end.AddDays(1).AddTicks(-1), ct)).ReturnsAsync([
                new PriceQuote { AssetListingId = 1, PriceTime = end, Currency = "USD", Price = 14 },
                new PriceQuote { AssetListingId = 2, PriceTime = end, Currency = "EUR", Price = 10 },
                new PriceQuote { AssetListingId = 1, PriceTime = end.AddDays(-14), Currency = "USD", Price = 12 }
            ]);
        var fx = new Mock<ICurrencyExchangeService>(MockBehavior.Strict);
        var start = end.AddYears(-2).AddDays(-7);
        fx.Setup(f => f.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "USD"), DefaultCurrency.PLN, start, end, ct))
            .ReturnsAsync([(end.AddYears(-2).AddDays(-1), 2m), (end.AddDays(-2), 4m)]);
        var missing = fx.Setup(f => f.GetExchangeRateAsync(It.Is<Currency>(c => c.ShortName == "EUR"), DefaultCurrency.PLN, start, end, ct));
        if (providerFails) missing.ThrowsAsync(new HttpRequestException());
        else missing.ReturnsAsync([]);
        var bonds = new Mock<IBondTransactionReader>();
        bonds.Setup(b => b.GetPositions(7, end.AddDays(1).AddTicks(-1), ct))
            .ReturnsAsync([new OwnerLedgerPosition(1, 2, end.AddDays(-10), null)]);
        var details = new Mock<IBondDetailsRepository>();
        details.Setup(d => d.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), ct)).ReturnsAsync([
            new BondDetails("Savings", "Issuer", date.AddDays(-10), date.AddYears(1),
                [new BondCalculationMethod { DateOperator = DateOperator.UntilDate, DateValue = "2026-06-08", Rate = 0 }],
                new Currency(840, "USD", "$"), BondType.InflationBond, 100m) { Id = 1 }
        ]);
        var listings = new Mock<IAssetListingRepository>();
        listings.Setup(l => l.GetByIds(It.IsAny<IReadOnlyCollection<long>>(), ct)).ReturnsAsync([]);
        var service = new HoldingPricesService(trades.Object, listings.Object, quotes.Object, bonds.Object,
            new BondDashboardContext(details.Object), new MoneyFlowRateCache(fx.Object), NullLogger<HoldingPricesService>.Instance);

        var rows = (await service.GetAsync(7, DefaultCurrency.PLN, date, ct)).Holdings;

        Assert.Equal(2, fx.Invocations.Count);
        var share = Assert.Single(rows, r => r.Ticker == "A");
        Assert.Equal(153m, share.Cost); // ((2 × 10 + 2) × 2 + 2 × 20 × 4) × 3/4
        Assert.Equal(168m, share.Value);
        Assert.Equal(24m, share.Prices[^3]);
        Assert.Null(share.Prices[^2]);
        Assert.Equal(56m, share.Prices[^1]);
        var fund = Assert.Single(rows, r => r.Ticker == "B");
        Assert.Null(fund.Value);
        Assert.Null(fund.Cost);
        Assert.Equal("No exchange rate", fund.Exclusion);
        var bond = Assert.Single(rows, r => r.Kind == "Bond");
        Assert.Equal(800m, bond.Cost);
        Assert.Equal(bond.Cost, bond.Value);
        Assert.Null(bond.Prices[^3]);
        Assert.Equal(400m, bond.Prices[^1]);
    }
}