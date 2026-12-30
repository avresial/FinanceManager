using FinanceManager.Application.MoneyFlow.Balances;
using FinanceManager.Application.MoneyFlow.InvestmentRate;
using FinanceManager.Contracts.Dashboard;
using FinanceManager.Domain.Currencies.Entities;
using FinanceManager.Domain.Currencies.Repositories;
using FinanceManager.Domain.Currencies.Services;
using FinanceManager.Domain.Transactions.Bonds.Dtos;
using FinanceManager.Domain.Transactions.Bonds.Entities;
using FinanceManager.Domain.Transactions.Bonds.Repositories;
using FinanceManager.Domain.Transactions.Investments.Entities;
using FinanceManager.Domain.Transactions.Investments.Repositories;
using FinanceManager.Domain.Transactions.Shared.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Trade = FinanceManager.Domain.Transactions.Investments.Repositories.IInvestmentTransactionRepository.UserCapitalFlowInput;

namespace FinanceManager.Tests.Unit.Application.Services;

[Trait("Category", "Unit")]
public class MonthlyInvestingServiceTests
{
    private static readonly DateTime _now = new(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc);
    private readonly Mock<ICurrencyExchangeService> _fx = new();
    private readonly List<BondLogEntry> _entries = [];

    private static Trade Buy(int offset, decimal price, string currency = "PLN") =>
        new(1, 1, DateOnly.FromDateTime(_now.AddMonths(offset)), InvestmentTransactionType.Buy, 1, price, null, currency);

    private Task<MonthlyInvesting> Calculate(params Trade[] trades)
    {
        var ct = TestContext.Current.CancellationToken;
        var repo = new Mock<IInvestmentTransactionRepository>();
        repo.Setup(x => x.GetCapitalFlowInputsByUser(1, DateOnly.FromDateTime(_now), ct)).ReturnsAsync(trades);
        var bonds = new Mock<IBondTransactionReader>();
        bonds.Setup(x => x.GetHistory(1, It.IsAny<OwnerHistoryQuery>(), ct))
            .ReturnsAsync((int _, OwnerHistoryQuery q, CancellationToken _) =>
                [.. _entries.Where(e => (q.Start == null || e.PostingDate >= q.Start) && e.PostingDate <= q.End)]);
        var details = new Mock<IBondDetailsRepository>();
        details.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyCollection<int>>(), ct))
            .ReturnsAsync([new BondDetails { Id = 1, UnitValue = 100, Currency = DefaultCurrency.PLN, Type = BondType.InflationBond }]);
        var currencies = new Mock<ICurrencyRepository>();
        currencies.Setup(x => x.GetCurrencies(ct)).Returns(new[] { DefaultCurrency.PLN, DefaultCurrency.USD }.ToAsyncEnumerable());
        return new MonthlyInvestingService(repo.Object, bonds.Object, details.Object, currencies.Object,
            new MoneyFlowRateCache(_fx.Object), NullLogger<MonthlyInvestingService>.Instance).GetAsync(1, DefaultCurrency.PLN, _now, ct);
    }

    [Fact]
    public async Task LateStart_IncludesSkippedMonthAndNetSalesWithFees()
    {
        var result = await Calculate(Buy(-3, 300) with { Fee = 1 }, Buy(-1, 50),
            Buy(-1, 100) with { Type = InvestmentTransactionType.Sell, Fee = 1 }, Buy(0, 100));
        Assert.Equal(new DateOnly(2025, 3, 1), result.FirstMonth);
        Assert.Equal([301m, 0, -49, 100], result.Amounts[^4..]);
        Assert.Equal(88, result.Average);
        Assert.Equal(1, result.Streak);
    }

    [Fact]
    public async Task BondPrincipalCombinesWithTrades_EmptyCurrentMonthPreservesStreak()
    {
        _entries.Add(new(1, _now.AddMonths(-3), 3, "", 1, "PLN", "", []));
        _entries.Add(new(2, _now.AddMonths(-2), -2, "", 1, "PLN", "", []));
        var result = await Calculate(Buy(-2, 250), Buy(-1, 50), Buy(0, 0) with { Fee = 5 });
        Assert.Equal([300m, 50, 50, 0], result.Amounts[^4..]);
        Assert.Equal(100, result.Average);
        Assert.Equal(3, result.Streak);
    }

    [Fact]
    public async Task EarlierInvestorUsesFullYear_OffsettingActivityBreaksStreak()
    {
        var result = await Calculate(Buy(-30, 200), Buy(-1, 120), Buy(0, 20),
            Buy(0, 20) with { Type = InvestmentTransactionType.Sell });
        Assert.Equal(10, result.Average);
        Assert.Equal(0, result.Streak);
    }

    [Fact]
    public async Task PostingDayRatesShareOneBoundedRange_SkipsUnavailableDays()
    {
        var start = new DateTime(2025, 2, 22, 0, 0, 0, DateTimeKind.Utc);
        _fx.Setup(x => x.GetExchangeRateAsync(DefaultCurrency.USD, DefaultCurrency.PLN, start, _now, It.IsAny<CancellationToken>()))
            .ReturnsAsync([(_now.AddMonths(-1).AddDays(-1), 4m), (_now, 5m)]);
        var result = await Calculate(Buy(-2, 10, "USD"), Buy(-1, 10, "USD"), Buy(0, 10, "USD"));
        Assert.Equal([0m, 40, 50], result.Amounts[^3..]);
        Assert.Equal(["USD"], result.SkippedCurrencies);
        Assert.Equal(30, result.Average);
        Assert.Single(_fx.Invocations);
    }
}